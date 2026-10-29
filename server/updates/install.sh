#!/usr/bin/env bash
set -euo pipefail

# Install the self-hosted APK update service on the KZ server.
# Run as root after copying this directory to /opt/vpn-updates.

install -d -m 0755 /opt/vpn-updates
install -d -m 0775 /var/lib/vpn-updates /var/lib/vpn-updates/apk
install -m 0755 /opt/vpn-updates/apk-updates.py /opt/vpn-updates/apk-updates.py
install -m 0644 /opt/vpn-updates/vpn-updates.service /etc/systemd/system/vpn-updates.service

if [ ! -f /var/lib/vpn-updates/manifest.json ]; then
    if [ -f /opt/vpn-updates/manifest.example.json ]; then
        install -m 0664 /opt/vpn-updates/manifest.example.json /var/lib/vpn-updates/manifest.json
    else
        printf '{ "updated_at": "%s", "apps": {} }\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > /var/lib/vpn-updates/manifest.json
        chmod 0664 /var/lib/vpn-updates/manifest.json
    fi
fi

systemctl daemon-reload
systemctl enable --now vpn-updates.service
systemctl status vpn-updates.service --no-pager

echo
echo "Next: merge server/updates/Caddyfile.snippet into the Caddy config and reload Caddy."
