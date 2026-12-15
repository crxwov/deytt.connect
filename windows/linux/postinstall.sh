#!/bin/sh
set -eu
systemd-sysusers /usr/lib/sysusers.d/deytt-connect.conf
# Package managers may clear sudo/pkexec variables. Use the original login UID
# in that case, never guess from the list of accounts on a multi-user host.
uid=${SUDO_UID:-${PKEXEC_UID:-}}
if [ -z "$uid" ] && [ -r /proc/self/loginuid ]; then
    uid=$(cat /proc/self/loginuid)
fi
case "$uid" in
    ''|*[!0-9]*|0|4294967295) ;;
    *)
        user=$(awk -F: -v uid="$uid" '$3 == uid && $3 >= 1000 && $3 != 65534 { print $1; exit }' /etc/passwd)
        case "$user" in
            ''|*[!a-zA-Z0-9_.-]*|-*) ;;
            *) printf 'm %s deytt-connect\n' "$user" | systemd-sysusers - ;;
        esac
        ;;
esac
if [ -d /run/systemd/system ]; then
    systemctl daemon-reload
    systemctl enable --now deytt-connect.socket
    systemctl try-restart deytt-connect.service
fi
