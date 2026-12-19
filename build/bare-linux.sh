#!/bin/sh
# Runs enkidu on a Debian or Ubuntu with only `curl`, which brings OpenSSL, and the time zones added: no .NET and no ICU.
set -eu

apt-get update -qq
apt-get install -y -qq curl tzdata > /dev/null
if find / -name 'libicu*' -not -path '/proc/*' 2> /dev/null | grep -q .; then
  echo "This system has ICU, so the check would prove nothing." >&2
  exit 1
fi

enkidu --version
enkidu status
enkidu tasks add morning --title Morning --prompt Hello --cron "0 8 * * *" --timezone Europe/London
enkidu stop
