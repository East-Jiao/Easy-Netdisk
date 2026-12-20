#!/usr/bin/env bash
# Usage: sudo bash install.sh release.tar.gz 20261220-1
# Run from the directory with easynetdisk.service. Nginx is configured separately.
set -euo pipefail
[[ $EUID == 0 && $# == 2 && $2 =~ ^[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || exit 2
base=/opt/EasyNetdisk
release="$base/releases/$2"
[[ ! -e "$release" ]] || { echo "Choose a new release id." >&2; exit 2; }
if ! id easynetdisk >/dev/null 2>&1; then
    useradd --system --home-dir /var/lib/easynetdisk --shell /usr/sbin/nologin easynetdisk
fi
install -d -m 0755 "$release"
install -d -m 0700 /etc/easynetdisk
if [[ ! -e /etc/easynetdisk/server.env ]]; then
    (umask 077; printf 'Identity__InviteCode=%s\n' "$(openssl rand -hex 20)" > /etc/easynetdisk/server.env)
fi
tar --no-same-owner -xzf "$1" -C "$release"
chmod 0755 "$release/EasyNetdisk.Server"
unit=/etc/systemd/system/easynetdisk.service
previous=$(readlink "$base/current" || true)
if [[ -f "$unit" ]]; then cp -p "$unit" "$release/previous.service"; fi
install -m 0644 easynetdisk.service "$unit"
ln -s "$release" "$base/next"
mv -Tf "$base/next" "$base/current"
systemctl daemon-reload
if systemctl restart easynetdisk && curl -fsS --retry 8 --retry-delay 1 --retry-connrefused http://127.0.0.1:5218/api/health; then
    systemctl enable easynetdisk
    exit 0
fi
systemctl stop easynetdisk
if [[ -n "$previous" ]]; then
    ln -sfn "$previous" "$base/current"
    if [[ -e "$release/previous.service" ]]; then
        cp -p "$release/previous.service" "$unit"
        systemctl daemon-reload
    fi
    systemctl start easynetdisk
fi
echo "Release failed. Check journalctl -u easynetdisk." >&2
exit 1
