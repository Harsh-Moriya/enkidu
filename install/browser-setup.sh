#!/bin/sh
# Installs what the agent's browser needs on a Linux server: Node.js, Google Chrome and Playwright's MCP server. Run it as an
# administrator:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/browser-setup.sh | sudo sh
#
# For x86_64 and arm64 systems with apt. All three go under /usr and /opt, which the sandbox shows to the programs it confines. It can be
# run again: only what is missing is installed. It touches no user's files and no enkidu; telling enkidu about the browser is
# described in the README.
#
# All of it is one { } group, which the shell reads whole before it runs any of it, so a download that stops early is a
# syntax error and does nothing.

fail() {
  printf 'enkidu browser setup: %s\n' "$*" >&2
  exit 1
}

say() {
  printf '%s\n' "$*"
}

# Downloads an https address into a file.
fetch() {
  curl -fsSL --proto '=https' -o "$2" "$1" < /dev/null || fail "$1 could not be downloaded."
}

# Installs a package with apt, refreshing the list of packages first when that is what it takes.
add_package() {
  apt-get install -y "$1" > /dev/null < /dev/null || { apt-get update > /dev/null < /dev/null && apt-get install -y "$1" > /dev/null < /dev/null; }
}

# Whether there is a Node.js new enough for the server, with npm.
node_will_do() {
  command -v npm > /dev/null 2>&1 || return 1
  found=$(node --version 2> /dev/null) || return 1
  found=${found#v}
  [ "${found%%.*}" -ge 20 ]
}

{
  set -eu

  node_version=24.24.0
  server=@playwright/mcp@0.0.88
  address=https://github.com/Harsh-Moriya/enkidu/releases/latest/download

  [ "$(uname -s)" = Linux ] || fail "this script is for Linux, and this is $(uname -s)."
  # Node.js and Debian name the processors each in their own way.
  case $(uname -m) in
    x86_64) node_arch=x64 chrome_arch=amd64 ;;
    aarch64 | arm64) node_arch=arm64 chrome_arch=arm64 ;;
    *) fail "it installs Google Chrome, which is built for x86_64 and arm64, and this is $(uname -m)." ;;
  esac
  [ "$(id -u)" = 0 ] || fail "it needs administrator rights. Run: curl -fsSL $address/browser-setup.sh | sudo sh"
  command -v apt-get > /dev/null 2>&1 || fail "it installs with apt, which this system does not have."

  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
  # apt reads a package as a user of its own.
  chmod 755 "$work"

  if node_will_do; then
    say "Node.js $(node --version) is already installed."
  else
    say "Installing Node.js $node_version into /opt."
    name=node-v$node_version-linux-$node_arch
    fetch "https://nodejs.org/dist/v$node_version/$name.tar.xz" "$work/$name.tar.xz"
    fetch "https://nodejs.org/dist/v$node_version/SHASUMS256.txt" "$work/SHASUMS256.txt"
    (cd "$work" && grep " $name.tar.xz\$" SHASUMS256.txt | sha256sum -c - > /dev/null 2>&1) ||
      fail "the Node.js download does not match its checksum, and was not installed."
    command -v xz > /dev/null 2>&1 || add_package xz-utils || fail "xz-utils, which unpacks Node.js, could not be installed."
    tar -xJf "$work/$name.tar.xz" -C /opt || fail "Node.js could not be unpacked."
    for program in node npm npx; do
      ln -sfn "/opt/$name/bin/$program" "/usr/local/bin/$program"
    done
  fi

  if command -v google-chrome > /dev/null 2>&1; then
    say "Google Chrome is already installed."
  else
    say "Installing Google Chrome. Its package also adds Google's apt source, so that apt keeps it up to date."
    fetch "https://dl.google.com/linux/direct/google-chrome-stable_current_$chrome_arch.deb" "$work/chrome.deb"
    export DEBIAN_FRONTEND=noninteractive
    apt-get install -y "$work/chrome.deb" > /dev/null < /dev/null ||
      { apt-get update > /dev/null < /dev/null && apt-get install -y "$work/chrome.deb" > /dev/null < /dev/null; } ||
      fail "Google Chrome could not be installed."
  fi

  if npm ls --global --prefix /usr/local "$server" > /dev/null 2>&1 < /dev/null; then
    say "$server is already installed."
  else
    say "Installing $server."
    npm install --global --prefix /usr/local --ignore-scripts --no-audit --no-fund "$server" > /dev/null < /dev/null ||
      fail "$server could not be installed."
  fi

  # setup.sh takes this step itself.
  if [ -z "${ENKIDU_SETUP:-}" ]; then
    say ""
    say "Done. To give the browser to enkidu, run as the user enkidu runs as: enkidu browser on"
  fi
}
