ISOLATED KZ VK SERVER STAGING — NOT DEPLOYED

Scope
  A second, independent userspace WireGuard backend and SRTP relay on our KZ host.
  Existing sing-box.service, TCP443, SSH22, /etc/sing-box, host routes, NAT,
  forwarding settings, packages, sudo policy and ordinary VPN are not changed.
  No VK account interaction, VK credential extraction, or VK invite access here.

Architecture
  Client transport -> VK TURN -> KZ UDP56001 SRTP relay -> 127.0.0.1:51888
  -> separate sing-box userspace WireGuard endpoint -> public IPv4 Internet.
  WireGuard authenticates the client. The SRTP listener itself is not a WG key check.
  Userspace WireGuard is not a kernel tunnel and requires no global NAT/forwarding.
  Private, localhost, shared address space, server's own public IP, multicast and IPv6
  destinations are rejected by the experimental backend. Client must fail closed for IPv6.
  Backend listens on a wildcard socket: existing UFW default deny for IPv4 AND IPv6
  is mandatory. Only UDP56001 receives a new allow rule. UDP51888 is never opened.

Pinned artifacts
  sing-box existing 1.14.1 Linux amd64, independent copy only:
    f766eb1d1733940b332cc65f38f899c6b5392c3f9e4a35d424da2d469510236e
  anton48/vk-turn-proxy, release srtp-build440, server-linux-amd64:
    commit 841ad828fd0632e623b0b9ab02ba56c28ff678ab
    SHA256 52aecde3b7b161789c6275abbba775a98600b786305ddb02c1880db10dae734c
  GitHub published asset digest and annotated-tag commit verified 2026-10-12.
  Hash pinning proves artifact identity, not freedom from upstream vulnerabilities.

Review and preparation
  Scripts require Python >=3.11 stdlib, systemd, ufw, iproute2, iptables-save,
  ip6tables-save and existing sing-box. At least 256 MiB and 1024 free inodes
  are required on deployment filesystems. Script directory/files and all parent
  directories must be root-owned, non-symlink, and not writable by group/others.
  Do not run directly from a prox-owned upload directory: copy the verified archive
  under /root, verify its SHA-256 and extract into a root-owned directory first.
  They never install/update packages and never attempt privilege escalation.
  Review all files, then copy this directory and ONLY a client's WG public key to
  a root-owned server directory. Do not upload client private keys or browser cookies.
  Re-check both UDP ports immediately before installation. The scripts do this too.

  python3 -B preflight.py

  Preflight accepts only narrow existing SSH22/HTTPS443 UFW rules with optional
  quoted comments. It also checks raw IPv4/IPv6 filter INPUT policy DROP, stock UFW
  hooks and every reachable ACCEPT: a NEW external UDP51888 packet must not match.
  Unknown hooks/targets or broad allows abort without modifying the firewall.
  If review is required, this explicit diagnostic option writes one root-only file:
  python3 -B preflight.py --save-firewall-report
  /root/kz-vk-firewall-report.json (refuses overwrite; contains no VPN private keys).

  python3 -B prepare.py --client-public-key-file /root/client-public.key --prepare-only

  This creates /var/lib/kz-vk-staging (0700) once, refuses to overwrite it, downloads
  and verifies a fixed relay, copies/validates the fixed engine, generates the server
  key only on the server, validates JSON, and prepares two restricted systemd units.
  It does NOT start services or modify UFW. Never print/cat backend.json.
  client-public.json contains only exportable public parameters, not private keys.
  Do not place generated secret-containing server files in OneDrive, chat or archives.

Apply — only after explicit action-time confirmation
  python3 -B install.py --confirm INSTALL-ISOLATED-VK-56001

  Requires exact known-host preconditions and staged-file hashes. Creates a root-only
  firewall/settings snapshot under /var/backups before applying. Uses root-owned
  standalone binaries, DynamicUser, no capabilities, resource limits, LoadCredential
  for the server-private configuration. Opens one specifically labelled IPv4 UDP rule
  only after BOTH separate services start. Does not enable startup automatically.
  Logs from both new processes are suppressed to avoid upstream key-error disclosure.
  A partial failure remains for explicit rollback; existing VPN must not be restarted.
  Stop/retry of a new service is separate from sing-box.service.

Reconcile a verification-only partial failure (do NOT repeat installation)
  python3 -B finish.py --confirm VERIFY-EXISTING-VK-56001

  Use only when both isolated services and the exact UDP56001 rule already exist.
  UFW can canonicalize the rule by omitting default "in" and "from any"; these exact
  defaults are accepted without broadening source, protocol, target or port.
  finish.py verifies protected ownership/backup/staging manifest, pinned live binaries,
  private configuration/template, units, active process image/arguments/listener PID,
  exact firewall delta/raw backend-port protection and unchanged original VPN/routes.
  Only after all checks pass does it add missing root-only rule-added/installed markers.
  No service, firewall, route or package operations are performed. E2E is not claimed.

Rollback — exact scope, recoverable files
  python3 -B rollback.py --confirm ROLLBACK-ISOLATED-VK-56001

  Stops/disables only kz-vk-relay.service and kz-vk-backend.service, removes only the
  exact marked new firewall rule after checking its semantics and rule-intent,
  verifies absence, and moves this deployment into distinct opt-/etc- archive names.
  Before and after deletion the entire UFW rule list must match the saved baseline
  apart from the exact owned rule. A changed/missing marker with an allow rule left
  behind, or any other concurrent rule edit, causes manual-review failure.
  Ambiguous rules/state/partial deletion never result in a completion message.
  No broad deletion and no automatic restoration of a possibly stale firewall snapshot.
  Staging remains root-only for diagnosis, with private keys; do not publish it.

Acceptance still required
  Local JSON validity does not prove relay connectivity. Verify actual SRTP handshake,
  WireGuard authentication, IPv4 egress, DNS, IPv6 fail-closed, abrupt transport failure,
  non-interference with ordinary VPN and tests on Yota during active restrictions.
  Switching the user's live VPN is not authorized by this staging package.
  A working VK path and guaranteed whitelist bypass are NOT claimed.

Sources
  https://sing-box.sagernet.org/configuration/endpoint/wireguard/
  https://raw.githubusercontent.com/SagerNet/sing-box/v1.14.1/protocol/wireguard/endpoint.go
  https://raw.githubusercontent.com/SagerNet/sing-box/v1.14.1/transport/wireguard/endpoint.go
  https://github.com/anton48/vk-turn-proxy/tree/841ad828fd0632e623b0b9ab02ba56c28ff678ab
  https://github.com/anton48/vk-turn-proxy/releases/tag/srtp-build440
