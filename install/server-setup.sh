#!/bin/sh
# Prepares a Linux server to run enkidu as a user of its own. Run it as an administrator, once, before install.sh:
#
#   curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/server-setup.sh | sudo sh
#
# It installs bubblewrap (the sandbox) where apt is there, creates the user enkidu without a password, turns on lingering for it so
# its services run from boot and when nobody is logged in, and adds the ssh keys of the administrator who ran it to the user's
# authorized_keys. Where Ubuntu lets bubblewrap make no sandbox (24.04 and later), it loads the AppArmor profile Ubuntu ships to
# allow it. It puts a command in /usr/local/bin that runs enkidu as that user, so that `enkidu status` works from the
# administrator's login. It can be run again: what is already done is left as it is, and a key is added only when it is not there.
# It does not install enkidu. That is install.sh, run as the new user.
#
# All of it is one { } group, which the shell reads whole before it runs any of it, so a download that stops early is a
# syntax error and does nothing.

fail() {
  printf 'enkidu server setup: %s\n' "$*" >&2
  exit 1
}

say() {
  printf '%s\n' "$*"
}

# Installs a package with apt, refreshing the list of packages first when that is what it takes.
add_package() {
  export DEBIAN_FRONTEND=noninteractive
  apt-get install -y "$1" > /dev/null < /dev/null || { apt-get update > /dev/null < /dev/null && apt-get install -y "$1" > /dev/null < /dev/null; }
}

# Whether the user can make a sandbox. It is tried as that user, since an administrator always can.
sandbox_works() {
  runuser -u "$1" -- bwrap --unshare-all --ro-bind / / true > /dev/null 2>&1 < /dev/null
}

# Puts a command named enkidu where every login finds it, which runs the program of the user it runs as. It gives nobody
# anything: who may not use sudo cannot use it.
add_command() {
  command=${ENKIDU_SYSTEM_ROOT:-}/usr/local/bin/enkidu
  mark='# Made by the server-setup.sh of enkidu, which replaces it when run again.'
  if [ -e "$command" ] && ! grep -qxF "$mark" "$command"; then
    say "$command is there already and was not made by this script, so it is left as it is."
    return 0
  fi

  mkdir -p "${command%/*}"
  { printf '#!/bin/sh\n%s\n' "$mark" && cat <<'COMMAND'
# Runs enkidu as the user enkidu, in the folder you are in where that user can read it.
user=enkidu
home=$(getent passwd "$user" | cut -d: -f6)
program=$home/.local/bin/enkidu
[ "$(id -un)" != "$user" ] || exec "$program" "$@"

uid=$(id -u "$user")
# The home folder of an administrator is closed to others. Said for the commands that read or write a file there.
run='[ -r . ] && [ -x . ] && case ${1:-} in move | backup) [ -w . ] ;; esac || { cd "$HOME" || exit 1
  case ${1:-} in move | backup | restore) printf "enkidu: running in %s, since the user enkidu cannot use the folder you are in.\n" "$HOME" >&2 ;; esac; }
exec "$0" "$@"'
if [ "$(id -u)" = 0 ]; then through=runuser; else through=sudo; fi
exec "$through" -u "$user" -- env -i HOME="$home" USER="$user" LOGNAME="$user" \
  PATH="$home/.local/bin:/usr/local/bin:/usr/bin:/bin" TERM="${TERM:-dumb}" LANG="${LANG:-C.UTF-8}" \
  XDG_RUNTIME_DIR="/run/user/$uid" sh -c "$run" "$program" "$@"
COMMAND
  } > "$command" || fail "$command could not be written."
  chmod 755 "$command"
}

# The home folder of a user, as the system keeps it.
home_of() {
  getent passwd "$1" | cut -d: -f6
}

{
  set -eu

  user=enkidu
  address=https://github.com/Harsh-Moriya/enkidu/releases/latest/download

  [ "$(uname -s)" = Linux ] || fail "this script is for Linux, and this is $(uname -s)."
  [ "$(id -u)" = 0 ] || fail "it needs administrator rights. Run: curl -fsSL $address/server-setup.sh | sudo sh"
  command -v useradd > /dev/null 2>&1 || fail "useradd was not found."
  command -v loginctl > /dev/null 2>&1 || fail "loginctl was not found. enkidu runs its service under systemd, which this server does not seem to have."

  # The sandbox for shell commands and tools. Without it they run with the rights of the user, behind the approvals.
  if command -v bwrap > /dev/null 2>&1; then
    say "bubblewrap is already installed."
  elif command -v apt-get > /dev/null 2>&1; then
    say "Installing bubblewrap."
    add_package bubblewrap || fail "bubblewrap could not be installed."
  else
    say "bubblewrap was not installed, since this is not a system with apt. Install it with your package manager, or the sandbox stays off."
  fi

  if id "$user" > /dev/null 2>&1; then
    say "The user $user is there already."
  else
    useradd --create-home --shell /bin/bash "$user"
    # A password that cannot be used, and not a locked account, so that logging in with a key is allowed.
    usermod -p '*' "$user"
    say "Created the user $user, who can log in only with a key."
  fi
  home=$(home_of "$user")
  [ -n "$home" ] || fail "the home folder of $user was not found."

  loginctl enable-linger "$user"
  say "Turned on lingering for $user, so that its service runs from boot."

  # The keys of the person who ran sudo, or of root when it was run as root.
  admin=${SUDO_USER:-root}
  keys=$(home_of "$admin")/.ssh/authorized_keys
  target=$home/.ssh/authorized_keys
  mkdir -p "$home/.ssh"
  if [ -s "$keys" ]; then
    [ -e "$target" ] || : > "$target"
    added=0
    while IFS= read -r key || [ -n "$key" ]; do
      case $key in '' | '#'*) continue ;; esac
      if ! grep -qxF -- "$key" "$target"; then
        printf '%s\n' "$key" >> "$target"
        added=$((added + 1))
      fi
    done < "$keys"
    say "Added $added of the ssh keys of $admin to $target."
  else
    say "$admin has no ssh keys to copy. Add yours to $target to log in as $user."
  fi
  chmod 700 "$home/.ssh"
  [ ! -e "$target" ] || chmod 600 "$target"
  chown -R "$user": "$home/.ssh"

  # Ubuntu 24.04 and later limit who may make a user namespace, which bubblewrap needs. Ubuntu ships a profile that allows
  # bubblewrap, and not the programs it runs, without lifting the limit for anything else.
  if command -v bwrap > /dev/null 2>&1 && ! sandbox_works "$user"; then
    if [ "$(sysctl -n kernel.apparmor_restrict_unprivileged_userns 2> /dev/null)" = 1 ] && command -v apt-get > /dev/null 2>&1; then
      say "Ubuntu stops bubblewrap from making a sandbox. Loading the AppArmor profile it ships to allow that."
      add_package apparmor-profiles || fail "apparmor-profiles could not be installed, so the sandbox stays off."
      install -m 644 /usr/share/apparmor/extra-profiles/bwrap-userns-restrict /etc/apparmor.d/bwrap-userns-restrict ||
        fail "the profile bwrap-userns-restrict could not be copied, so the sandbox stays off."
      apparmor_parser -r /etc/apparmor.d/bwrap-userns-restrict || fail "the profile bwrap-userns-restrict could not be loaded, so the sandbox stays off."
    fi
    if ! sandbox_works "$user"; then
      say "bubblewrap cannot make a sandbox on this server, so commands run unconfined. After installing enkidu, run enkidu status to see why."
    fi
  fi

  add_command

  # setup.sh takes these steps itself.
  if [ -z "${ENKIDU_SETUP:-}" ]; then
    say ""
    say "Done. From your own computer, log in as $user and install enkidu:"
    say "  ssh $user@<this server>"
    say "  curl -fsSL $address/install.sh | sh"
    say "Then log out and in once, so that ~/.local/bin is on the PATH, and run: enkidu startup on"
    say "From this login too, enkidu runs as the user $user."
  fi
}
