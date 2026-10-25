#!/usr/bin/env bash
# KZ-only speed tuning for VPS (safe-ish rollback, owner-run only)
set -euo pipefail

CONF=/etc/sing-box/config.json
BACKUP_DIR=/var/backups
stamp=$(date +%Y%m%d-%H%M%S)
backup=$BACKUP_DIR/sing-box-$stamp.json
TMP_CONF=/etc/sing-box/config.json.speedcheck
SYSCTL=/etc/sysctl.d/99-vpn-speed.conf

# Backup current sing-box config
cp -a "$CONF" "$backup"
chmod 600 "$backup"
echo "backup=$backup"

# Add or update inbound multiplex only in KZ VLESS config. Validate before applying.
python3 - <<'PY'
import json
src = "/etc/sing-box/config.json"
dst = "/etc/sing-box/config.json.speedcheck"
with open(src) as f:
    data = json.load(f)
ib = data["inbounds"][0]
ib["multiplex"] = {"enabled": True, "padding": True}
with open(dst, "w") as f:
    json.dump(data, f, indent=2)
    f.write("\n")
PY

sing-box check -c "$TMP_CONF"
install -m 600 "$TMP_CONF" "$CONF"
rm -f "$TMP_CONF"

cat >"$SYSCTL" <<'EOF'
net.core.somaxconn=65535
net.ipv4.tcp_max_syn_backlog=8192
net.core.netdev_max_backlog=5000
net.core.rmem_max=16777216
net.core.wmem_max=16777216
net.ipv4.tcp_rmem=4096 87380 16777216
net.ipv4.tcp_wmem=4096 65536 16777216
net.ipv4.tcp_congestion_control=cubic
net.ipv4.tcp_fastopen=3
net.ipv4.tcp_mtu_probing=1
EOF
sysctl --system >/tmp/sysctl-speedapply.out 2>&1 || true

systemctl restart sing-box.service
sleep 2
systemctl is-active sing-box.service
ss -ltnp | grep ':443 ' || true
echo "done"
