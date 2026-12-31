#!/bin/sh
# Sets up enkidu with its web app and a browser on a fresh Linux server, in one go. Run it as an administrator, with the name the app is to
# have, which a DNS record points at this server:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.sh | sudo sh -s -- app.example.com
#
# It runs web-setup.sh (HTTPS), server-setup.sh (the user enkidu and the sandbox), browser-setup.sh (Node.js, Chrome and
# Playwright's MCP server) and, as that user, install.sh, all from the same release. A server with less than 4 GB of memory
# and no swap gets a swap file of 4 GB. Then it turns on starting at boot, the browser and the web app, and makes the code that
# adds the first device. The rest, such as the key of a model provider, is set up in the app. It can be run again: that
# updates enkidu and makes a new code. With --no-browser beside the name, the browser is left out.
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
  (
    cd "$home" && exec runuser -u "$user" -- env -i \
      HOME="$home" USER="$user" LOGNAME="$user" PATH="$home/.local/bin:/usr/local/bin:/usr/bin:/bin" LANG=C.UTF-8 \
      XDG_RUNTIME_DIR="/run/user/$uid" "$@" < /dev/null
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
    printf '%s\n' "$swapfile none swap sw 0 0" >> "$root/etc/fstab"
    say "Added 4 GB of swap, since this server has little memory."
  else
    rm -f "$swapfile"
    say "No swap was added: this server does not allow a swap file."
  fi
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
  usage="curl -fsSL $address/setup.sh | sudo sh -s -- app.example.com [--no-browser]"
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
  for word in "$@"; do
    case $word in
      --no-browser) browser= ;;
      -*) fail "it does not know $word. Run: $usage" ;;
      *) [ -z "$domain" ] || fail "it takes one name, not $domain and $word. Run: $usage"
         domain=$(printf '%s' "$word" | tr 'A-Z' 'a-z') ;;
    esac
  done
  [ -n "$domain" ] || fail "give the name the web app is to have. Run: $usage"
  [ "$(id -u)" = 0 ] || fail "it needs administrator rights. Run: $usage"

  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT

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

  # First, since it refuses a name or ports that will not do before it changes anything.
  sh "$work/web-setup.sh" "$domain" < /dev/null || fail "HTTPS was not set up, so nothing else was done."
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
  quietly_as_user "$program" startup on || fail "the service was not set to start at boot."
  if [ -n "$browser" ]; then
    quietly_as_user "$program" browser on || fail "the browser was not given to enkidu."
  fi
  quietly_as_user "$program" web on "$domain" || fail "the web app was not turned on."
  say ""
  as_user "$program" web pair || fail "no pairing code was made."

  say ""
  say "Then, in the app, under More: store your provider key in Models and providers, and set your time zone in Settings."
  say "Run this command again to update enkidu, or for a new code."
}
