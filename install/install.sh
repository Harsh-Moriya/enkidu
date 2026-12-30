#!/bin/sh
# Installs enkidu, or updates it when it is already installed. Run it as:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/install.sh | sh
#
#   ENKIDU_VERSION=v0.1.0         install that release, not the latest
#   ENKIDU_INSTALL_DIR=/some/dir  install there, not in ~/.local/bin
#   ENKIDU_RELEASE_URL=<address>  download from there, not from GitHub (for tests)
#
# All of it is one { } group, which the shell reads whole before it runs any of it, so a download that stops early is a
# syntax error and does nothing.

fail() {
  printf 'enkidu install: %s\n' "$*" >&2
  exit 1
}

say() {
  printf '%s\n' "$*"
}

# The installed program with nothing to read, so that it cannot take what is left of this script from the pipe.
enkidu_here() {
  program=$1
  shift
  "$program" "$@" < /dev/null
}

hash_of() {
  sha256sum "$1" | awk '{ print $1 }'
}

{
  set -eu

  # This is about the enkidu on this computer, and a server named here would also be what the service it starts is given.
  unset ENKIDU_REMOTE ENKIDU_REMOTE_PROGRAM

  repository=Harsh-Moriya/enkidu
  secure="--proto =https --tlsv1.2"
  if [ -n "${ENKIDU_RELEASE_URL:-}" ]; then
    base=${ENKIDU_RELEASE_URL%/}
    secure=
  elif [ -n "${ENKIDU_VERSION:-}" ]; then
    base=https://github.com/$repository/releases/download/$ENKIDU_VERSION
  else
    base=https://github.com/$repository/releases/latest/download
  fi

  [ "$(uname -s)" = Linux ] || fail "this script is for Linux, and this is $(uname -s). On Windows, use install.ps1 from the same place."
  case $(uname -m) in
    x86_64 | amd64) platform=linux-x64 ;;
    aarch64 | arm64) platform=linux-arm64 ;;
    *) fail "there is no enkidu for a $(uname -m) processor. It is built for x86-64 and arm64." ;;
  esac

  command -v curl > /dev/null 2>&1 || fail "curl is needed and was not found. On Debian and Ubuntu: sudo apt install curl"
  command -v sha256sum > /dev/null 2>&1 || fail "sha256sum is needed and was not found. It is part of coreutils."
  [ -n "${HOME:-}" ] || fail "HOME is not set."

  dir=${ENKIDU_INSTALL_DIR:-$HOME/.local/bin}
  target=$dir/enkidu
  mkdir -p "$dir" || fail "could not make the folder $dir."
  # In the folder of the program, so that putting it in place is one rename.
  work=$(mktemp -d "$dir/.enkidu-install.XXXXXX") || fail "could not write in $dir."
  trap 'rm -rf "$work"' EXIT

  download() {
    # shellcheck disable=SC2086
    curl --fail --silent --show-error --location --retry 2 $secure --output "$2" "$1" \
      || fail "could not download $1. If this is a new release, it may not be published yet."
  }

  asset=enkidu-$platform
  download "$base/SHA256SUMS" "$work/SHA256SUMS"
  expected=$(awk -v name="$asset" '$2 == name || $2 == "*" name { print $1 }' "$work/SHA256SUMS")
  [ -n "$expected" ] || fail "this release has no build for $platform."
  download "$base/$asset" "$work/enkidu"
  actual=$(hash_of "$work/enkidu")
  [ "$actual" = "$expected" ] || fail "the program that was downloaded does not match its checksum, so it was not installed. Nothing was changed."

  chmod +x "$work/enkidu"
  if ! new_version=$("$work/enkidu" --version 2>&1 < /dev/null); then
    fail "the program that was downloaded does not run here, so it was not installed. Nothing was changed. It needs Linux with glibc, such as Debian, Ubuntu or Fedora, and OpenSSL. It said: $new_version"
  fi

  if [ ! -e "$target" ]; then
    mv -f "$work/enkidu" "$target" || fail "could not put the program in $target."
    say "Installed $new_version in $target."
    case ":$PATH:" in
      *":$dir:"*) ;;
      *) say "$dir is not on your PATH. For this shell, and put it in ~/.profile to keep it:  export PATH=\"$dir:\$PATH\"" ;;
    esac
    # setup.sh takes these steps itself.
    if [ -z "${ENKIDU_SETUP:-}" ]; then
      say "Next: enkidu providers add openrouter   (stores your key; it asks without showing it), then enkidu to chat."
      say "On a server also: enkidu startup on, and sudo loginctl enable-linger \$USER. See the README, Run on a server."
    fi
    exit 0
  fi

  if [ "$(hash_of "$target")" = "$actual" ]; then
    say "$new_version is already up to date, in $target."
    exit 0
  fi

  old_version=$(enkidu_here "$target" --version 2>&1) || old_version="an old version"
  say "Updating $old_version to $new_version."

  # What stop answers says whether the service ran, so that it runs again afterwards and a stopped one stays stopped.
  stopped=$(enkidu_here "$target" stop 2>&1) || stopped=
  case $stopped in
    *"has stopped"*) running=yes ;;
    *) running=no ;;
  esac

  # A new version may change the database when it first starts, and an older program cannot read it back.
  backups=$HOME/enkidu-backups
  mkdir -p "$backups"
  if saved=$(enkidu_here "$target" backup --output "$backups" 2>&1); then
    say "$saved"
  else
    say "No backup was made, which does not stop the update: $saved"
  fi
  # The backup starts the service when none runs, and the file must not be in use when it is replaced.
  enkidu_here "$target" stop > /dev/null 2>&1 || true

  mv -f "$work/enkidu" "$target" || fail "could not replace $target. The old program is still there."

  if [ "$running" = yes ]; then
    say "Starting the service again."
    enkidu_here "$target" status || say "The service did not start. Run enkidu status to see why."
  fi
  say "Updated to $new_version."
}
