#!/bin/sh
# Sets up enkidu with its web app and a browser on a fresh Linux server, in one go. Run it as an administrator, with the name the app is to
# have:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.sh | sudo sh -s -- app.example.com
#
# To move here from another computer, give the file `enkidu move` wrote there as well; it asks for the file's code:
#
#   curl -fsSL .../setup.sh | sudo sh -s -- app.example.com enkidu-move-20261231-101500.zip
#
# It runs web-setup.sh (HTTPS), server-setup.sh (the user enkidu and the sandbox), browser-setup.sh (Node.js, Chrome and
# Playwright's MCP server) and, as that user, install.sh, all from the same release. A server with less than 4 GB of memory
# and no swap gets a swap file of 4 GB. A move file is restored next, over nothing that has chats of its own. Then it turns on
# starting at boot and the browser. Where the name does not reach this server yet, it says which DNS record to change and
# waits, since Caddy gets its certificate only for a name that does; then it turns on the web app and makes the code that adds
# a device. The rest, such as the key of a model provider, is set up in the app. It can be run again: that updates enkidu and
# makes a new code. With --no-browser beside the name, the browser is left out, and with --no-wait it does not wait.
#
#   ENKIDU_VERSION=v0.1.0         set up that release, not the latest
#   ENKIDU_RELEASE_URL=<address>  download from there, not from GitHub (for tests)
#
# All of it is one { } group, which the shell reads whole before it runs any of it, so a download that stops early is a
# syntax error and does nothing.

fail() {
  printf 'enkidu setup: %s\n' "$*" >&2
  exit 1
}

say() {
  printf '%s\n' "$*"
}

# Runs a command as the new user, in its home folder, with none of the administrator's environment. XDG_RUNTIME_DIR is how
# systemctl finds the user's own systemd, which a login would have set.
as_user() {
  piped_as_user "$@" < /dev/null
}

# The same, with what is piped here as what the command reads.
piped_as_user() {
  (
    cd "$home" && exec runuser -u "$user" -- env -i \
      HOME="$home" USER="$user" LOGNAME="$user" PATH="$home/.local/bin:/usr/local/bin:/usr/bin:/bin" LANG=C.UTF-8 \
      XDG_RUNTIME_DIR="/run/user/$uid" "$@"
  )
}

# Gives a server with little memory and no swap a swap file, so that a browser does not end what else runs. A server that
# cannot have one is set up all the same.
add_swap() {
  root=${ENKIDU_SYSTEM_ROOT:-}
  [ -r "$root/proc/meminfo" ] && [ -r "$root/proc/swaps" ] || return 0
  memory=0
  while read -r key value rest; do
    [ "$key" != MemTotal: ] || memory=$value
  done < "$root/proc/meminfo"
  # A server sold with 4 GB has a little less than that. The first line of swaps names the columns.
  { [ "$memory" -gt 0 ] && [ "$memory" -lt 3500000 ] && ! grep -q '^/' "$root/proc/swaps"; } || return 0

  swapfile=$root/swapfile
  [ ! -e "$swapfile" ] || return 0
  free=$(df -Pk "$root/" | { read -r header && read -r device blocks used available rest && printf '%s' "$available"; })
  if [ "${free:-0}" -lt 8000000 ]; then
    say "No swap was added: this server has little memory, and less than 8 GB of free disk."
    return 0
  fi

  if { fallocate -l 4G "$swapfile" && chmod 600 "$swapfile" && mkswap "$swapfile" && swapon "$swapfile"; } > /dev/null 2>&1 < /dev/null; then
    # On a line of its own even where the last line of the file has no end; an empty line there does no harm.
    printf '\n%s\n' "$swapfile none swap sw 0 0" >> "$root/etc/fstab"
    say "Added 4 GB of swap, since this server has little memory."
  else
    rm -f "$swapfile"
    say "No swap was added: this server does not allow a swap file."
  fi
}

ask_code() {
  printf 'Code of the move file: ' >&2
  IFS= read -r code <&3 || fail "no code was typed, so the move file was not restored."
}

# Restores the move file, asking again for a code that does not open it. Whatever else stops it, the server is left with its
# service running.
restore_move() {
  # Only the new user may read the copy: it holds every chat.
  { (umask 077 && cp "$move" "$work/move.zip") && chown "$user" "$work/move.zip"; } || fail "the move file could not be copied."
  # Nothing may be using the home folder meanwhile.
  quietly_as_user "$program" stop || fail "the service that is running could not be stopped."
  tries=1
  until printf '%s\n' "$code" | piped_as_user "$program" restore "$work/move.zip" --if-unused > "$work/said" 2>&1; do
    cat "$work/said" >&2
    if [ "$tries" -ge 3 ] || ! grep -q 'does not open the keys' "$work/said"; then
      as_user "$program" startup on > /dev/null 2>&1 || true
      fail "the move file was not restored. Run this again, or without the file to keep what is here."
    fi
    tries=$((tries + 1))
    ask_code
  done
  cat "$work/said"
  rm -f "$work/move.zip"
}

# The addresses the name leads to, on one line.
leads_to() {
  getent ahostsv4 "$domain" 2> /dev/null | {
    found=
    while read -r address rest; do
      case " $found " in *" $address "*) ;; *) found="$found $address" ;; esac
    done
    printf '%s' "${found# }"
  }
}

# Ends the server on port 80 where one is up, so that none stays behind to take the port from Caddy or a later run.
stop_server() {
  [ -n "$server" ] || return 0
  kill "$server" 2> /dev/null || true
  wait "$server" 2> /dev/null || true
  server=
}

# Whether what is sent to the name arrives here: the name is this server's own address, or a file served on port 80 comes back
# by way of it, as it must for a server whose public address is its provider's.
reaches_here() {
  own=" $(hostname -I 2> /dev/null) "
  for address in $(leads_to); do
    case $own in *" $address "*) return 0 ;; esac
  done

  command -v python3 > /dev/null 2>&1 || return 1
  token=$(mktemp "$work/probe/XXXXXXXX")
  name=${token##*/}
  printf '%s' "$name" > "$token"
  python3 -m http.server 80 --directory "$work/probe" > /dev/null 2>&1 < /dev/null &
  server=$!
  sleep 1
  answer=$(curl --silent --max-time 5 "http://$domain/$name" 2> /dev/null < /dev/null) || answer=
  stop_server
  [ "$answer" = "$name" ]
}

# Waits until the name reaches this server, so that Caddy is not turned away by those who give out certificates, who then make
# it wait. A name that Caddy has a site for, or a port 80 that it already listens on, is left to it.
wait_for_name() {
  [ -z "$no_wait" ] || return 0
  ! grep -qx "$domain {" "${ENKIDU_SYSTEM_ROOT:-}/etc/caddy/enkidu.caddy" 2> /dev/null || return 0
  [ -z "$(ss -Htln '( sport = :80 )' 2> /dev/null)" ] || return 0
  mkdir -p "$work/probe"
  chmod 755 "$work/probe"
  if command -v ufw > /dev/null 2>&1 && ufw status 2> /dev/null | grep -q '^Status: active'; then
    ufw allow 80/tcp > /dev/null || true
  fi

  tries=0
  until reaches_here; do
    if [ "$tries" = 0 ]; then
      found=$(leads_to)
      say ""
      say "$domain does not reach this server yet. At your DNS provider, point an A record for $domain at this server's"
      say "public address, and let in ports 80 and 443 in your server provider's firewall. It leads to ${found:-nothing} now."
      say "Waiting. If it already points here, press Ctrl+C and run this again with --no-wait, and without the move file."
    fi
    tries=$((tries + 1))
    [ "$tries" -lt 180 ] ||
      fail "$domain still does not reach this server. Enkidu is installed: once the name points here, run this again, without the move file."
    sleep 10
  done
}

# Runs a command as the new user, and shows what it said only when it fails.
quietly_as_user() {
  as_user "$@" > "$work/said" 2>&1 || { cat "$work/said" >&2; return 1; }
}

{
  set -eu

  user=enkidu
  repository=Harsh-Moriya/enkidu
  address=https://github.com/$repository/releases/latest/download
  usage="curl -fsSL $address/setup.sh | sudo sh -s -- app.example.com [move-file.zip] [--no-browser] [--no-wait]"
  secure="--proto =https --tlsv1.2"
  if [ -n "${ENKIDU_RELEASE_URL:-}" ]; then
    base=${ENKIDU_RELEASE_URL%/}
    secure=
  elif [ -n "${ENKIDU_VERSION:-}" ]; then
    base=https://github.com/$repository/releases/download/$ENKIDU_VERSION
  else
    base=$address
  fi

  [ "$(uname -s)" = Linux ] || fail "this script is for Linux, and this is $(uname -s)."
  domain=
  browser=1
  no_wait=
  move=
  for word in "$@"; do
    case $word in
      --no-browser) browser= ;;
      --no-wait) no_wait=1 ;;
      -*) fail "it does not know $word. Run: $usage" ;;
      *.zip) [ -z "$move" ] || fail "it takes one move file. Run: $usage"
             move=$word ;;
      *) [ -z "$domain" ] || fail "it takes one name, not $domain and $word. Run: $usage"
         domain=$(printf '%s' "$word" | tr 'A-Z' 'a-z') ;;
    esac
  done
  [ -n "$domain" ] || fail "give the name the web app is to have. Run: $usage"
  [ "$(id -u)" = 0 ] || fail "it needs administrator rights. Run: $usage"
  if [ -n "$move" ]; then
    [ -r "$move" ] || fail "there is no file at $move."
    # The script itself is what standard input holds, so the code is asked of the terminal. Asked now, while the person is here.
    tty=${ENKIDU_SYSTEM_ROOT:-}/dev/tty
    (: < "$tty") 2> /dev/null || fail "it asks for the code of the move file, which needs a terminal."
    exec 3< "$tty"
    ask_code
  fi

  work=$(mktemp -d)
  server=
  trap 'stop_server; rm -rf "$work"' EXIT
  # So that an interrupted run cleans up too. A program started in the background does not hear Ctrl+C itself.
  trap 'exit 129' HUP
  trap 'exit 130' INT
  trap 'exit 143' TERM

  # All of them before any of them runs, so that a release that lacks one changes nothing.
  for script in web-setup.sh server-setup.sh ${browser:+browser-setup.sh} install.sh; do
    # shellcheck disable=SC2086
    curl --fail --silent --show-error --location --retry 2 $secure --output "$work/$script" "$base/$script" ||
      fail "could not download $base/$script. Nothing was changed."
  done
  # The new user reads install.sh from here.
  chmod 755 "$work"
  chmod 644 "$work"/*.sh

  # Each script then leaves out the next steps it would name, which are taken here.
  export ENKIDU_SETUP=1

  # First, so that a name or ports that will not do are refused before anything is changed.
  ENKIDU_WEB_CHECK=1 sh "$work/web-setup.sh" "$domain" < /dev/null || fail "HTTPS was not set up, so nothing else was done."
  sh "$work/server-setup.sh" < /dev/null || fail "the server was not prepared, so enkidu was not installed."
  add_swap
  if [ -n "$browser" ]; then
    sh "$work/browser-setup.sh" < /dev/null ||
      fail "the browser was not installed, so enkidu was not either. Run this again, or with --no-browser to leave it out."
  fi

  home=$(getent passwd "$user" | cut -d: -f6)
  uid=$(id -u "$user")
  # Lingering starts the user's systemd, and this waits until it is there.
  systemctl start "user@$uid.service" || fail "the systemd of the user $user did not start. See: journalctl -u user@$uid"

  as_user env ENKIDU_SETUP=1 ENKIDU_VERSION="${ENKIDU_VERSION:-}" ENKIDU_RELEASE_URL="${ENKIDU_RELEASE_URL:-}" \
    sh "$work/install.sh" || fail "enkidu was not installed."

  program=$home/.local/bin/enkidu
  [ -z "$move" ] || restore_move
  quietly_as_user "$program" startup on || fail "the service was not set to start at boot."
  if [ -n "$browser" ]; then
    quietly_as_user "$program" browser on || fail "the browser was not given to enkidu."
  fi
  # Only now, so that the certificate is not asked for before the name has arrived.
  wait_for_name
  ENKIDU_WEB_CHECK= sh "$work/web-setup.sh" "$domain" < /dev/null || fail "HTTPS was not set up."
  # The port web-setup.sh forwards to, whatever a restored config.yaml says.
  quietly_as_user "$program" web on "$domain" --port 47319 || fail "the web app was not turned on."
  say ""
  as_user "$program" web pair || fail "no pairing code was made."

  say ""
  say "Then, in the app, under More: store your provider key in Models and providers, and set your time zone in Settings."
  say "Enkidu runs as a user of its own, $user. \`enkidu status\` and its other commands work from this login too."
  say "Run this command again to update enkidu, or for a new code."
}
