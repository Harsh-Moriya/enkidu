#!/bin/sh
# Puts HTTPS in front of enkidu's web app on a Linux server: installs Caddy and has it forward a domain name to the app.
# Run it as an administrator, with the name the app is to have, which a DNS record points at this server:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/web-setup.sh | sudo sh -s -- app.example.com
#
# A second word is the port the app listens on, 47319 unless `enkidu web on` is given another. With ENKIDU_WEB_CHECK=1 it
# only says whether the name, the port and the system will do, and changes nothing. For systems with apt. Caddy
# comes from its own apt repository, so that apt keeps it up to date. It can be run again, such as for another name, and
# leaves the other sites of a Caddy that is there as they are. It touches no user's files and no enkidu: turning the web app
# on is `enkidu web on`, run as the user enkidu runs as.
#
# All of it is one { } group, which the shell reads whole before it runs any of it, so a download that stops early is a
# syntax error and does nothing.

fail() {
  printf 'enkidu web setup: %s\n' "$*" >&2
  exit 1
}

say() {
  printf '%s\n' "$*"
}

# Downloads an https address into a file.
fetch() {
  curl -fsSL --proto '=https' -o "$2" "$1" < /dev/null || fail "$1 could not be downloaded."
}

# Installs packages with apt, refreshing the list of packages first when that is what it takes.
add_packages() {
  apt-get install -y "$@" > /dev/null < /dev/null || { apt-get update > /dev/null < /dev/null && apt-get install -y "$@" > /dev/null < /dev/null; }
}

# Whether the word is a host name with a dot. It goes into Caddy's configuration, so nothing else is let through.
is_name() {
  case $1 in
    *[!a-z0-9.-]* | .* | *. | -* | *..*) return 1 ;;
    *.*) ;;
    *) return 1 ;;
  esac
  # An address ends in digits, and is not a name.
  case ${1##*.} in *[a-z]*) return 0 ;; esac
  return 1
}

# Whether the Caddyfile is the one the package put there, which only serves a welcome page.
is_as_installed() {
  shipped=$(dpkg-query -W -f='${Conffiles}' caddy 2> /dev/null | awk '$1 == "/etc/caddy/Caddyfile" { print $2 }')
  [ -n "$shipped" ] && [ "$(md5sum < "$1" | cut -d ' ' -f 1)" = "$shipped" ]
}

install_caddy() {
  say "Installing Caddy from its apt repository."
  repository=https://dl.cloudsmith.io/public/caddy/stable
  add_packages debian-keyring debian-archive-keyring apt-transport-https curl gnupg || fail "what Caddy's repository needs could not be installed."
  fetch "$repository/gpg.key" "$work/caddy.key"
  fetch "$repository/debian.deb.txt" "$work/caddy.list"
  gpg --dearmor < "$work/caddy.key" > "$work/caddy.gpg" || fail "the key of Caddy's repository could not be read."
  install -D -m 644 "$work/caddy.gpg" "$root/usr/share/keyrings/caddy-stable-archive-keyring.gpg"
  install -D -m 644 "$work/caddy.list" "$root/etc/apt/sources.list.d/caddy-stable.list"
  { apt-get update > /dev/null < /dev/null && apt-get install -y caddy > /dev/null < /dev/null; } || fail "Caddy could not be installed."
}

# Writes the site, and has the Caddyfile read it. What was there is put back when Caddy refuses the result.
configure_caddy() {
  site=$root/etc/caddy/enkidu.caddy
  main=$root/etc/caddy/Caddyfile
  line='import enkidu.caddy'
  printf '%s {\n\treverse_proxy 127.0.0.1:%s\n}\n' "$domain" "$port" > "$work/site"
  if [ ! -s "$main" ] || is_as_installed "$main"; then
    printf '%s\n' "$line" > "$work/main"
  elif grep -qxF "$line" "$main"; then
    cat "$main" > "$work/main"
  else
    { cat "$main" && printf '\n%s\n' "$line"; } > "$work/main"
  fi

  [ ! -e "$site" ] || cp "$site" "$work/site.before"
  [ ! -e "$main" ] || cp "$main" "$work/main.before"
  install -D -m 644 "$work/site" "$site"
  install -D -m 644 "$work/main" "$main"
  if ! caddy validate --config "$main" --adapter caddyfile > /dev/null 2> "$work/refusal" < /dev/null; then
    if [ -e "$work/site.before" ]; then cp "$work/site.before" "$site"; else rm -f "$site"; fi
    if [ -e "$work/main.before" ]; then cp "$work/main.before" "$main"; else rm -f "$main"; fi
    cat "$work/refusal" >&2
    fail "Caddy refuses the new configuration, so the one that was there is kept."
  fi
}

{
  set -eu
  export LC_ALL=C
  export DEBIAN_FRONTEND=noninteractive

  address=https://github.com/Harsh-Moriya/enkidu/releases/latest/download
  usage="curl -fsSL $address/web-setup.sh | sudo sh -s -- app.example.com"
  # Stands for / in the tests.
  root=${ENKIDU_SYSTEM_ROOT:-}
  port=${2:-47319}

  [ "$(uname -s)" = Linux ] || fail "this script is for Linux, and this is $(uname -s)."
  [ -n "${1:-}" ] || fail "give the name the web app is to have. Run: $usage"
  domain=$(printf '%s' "$1" | tr 'A-Z' 'a-z')
  is_name "$domain" || fail "\"$1\" is not a host name. Give the name alone, such as app.example.com."
  case $port in
    *[!0-9]* | 0* | ??????*) fail "\"$port\" is not a port." ;;
  esac
  { [ "$port" -le 65535 ] && [ "$port" != 80 ] && [ "$port" != 443 ]; } || fail "the app cannot listen on port $port."
  [ "$(id -u)" = 0 ] || fail "it needs administrator rights. Run: $usage"
  command -v apt-get > /dev/null 2>&1 || fail "it installs with apt, which this system does not have."

  others=$(ss -Htlnp '( sport = :80 or sport = :443 )' | grep -v '"caddy"' || true)
  [ -z "$others" ] || fail "another program listens on port 80 or 443, which Caddy needs: $others"
  [ -z "${ENKIDU_WEB_CHECK:-}" ] || exit 0

  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT

  if command -v caddy > /dev/null 2>&1; then
    say "Caddy is already installed."
  else
    install_caddy
  fi

  configure_caddy
  { systemctl enable --now caddy > /dev/null 2>&1 < /dev/null && { systemctl reload caddy < /dev/null || systemctl restart caddy < /dev/null; }; } ||
    fail "Caddy could not be started. See: journalctl -u caddy"
  say "Caddy forwards https://$domain to 127.0.0.1:$port."

  if command -v ufw > /dev/null 2>&1 && ufw status 2> /dev/null | grep -q '^Status: active'; then
    { ufw allow 80/tcp > /dev/null && ufw allow 443/tcp > /dev/null; } || fail "ports 80 and 443 could not be opened in ufw."
    say "The firewall of this server, ufw, now lets in ports 80 and 443."
  fi

  say "If your provider has a firewall of its own, such as a network security group on Azure, let in ports 80 and 443 there too."
  getent ahosts "$domain" > /dev/null 2>&1 ||
    say "$domain does not lead anywhere yet. Point a DNS record for it at this server; Caddy gets its certificate once it does."

  # setup.sh takes these steps itself.
  if [ -z "${ENKIDU_SETUP:-}" ]; then
    say ""
    say "Done. As the user enkidu runs as, turn the web app on and add your phone:"
    if [ "$port" = 47319 ]; then
      say "  enkidu web on $domain"
    else
      say "  enkidu web on $domain --port $port"
    fi
    say "  enkidu web pair"
  fi
}
