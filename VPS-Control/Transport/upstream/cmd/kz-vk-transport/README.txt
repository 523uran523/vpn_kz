KZ VK Transport - isolated Windows-compatible console helper
License: GPL-3.0-or-later. Retain the upstream LICENSE and source when distributing.

This is a transport component, NOT a complete VPN application. It never creates
a TUN device, changes routing/DNS/firewall, starts/stops sing-box, or touches Claude.
It forwards ONLY WireGuard-framed encrypted UDP datagrams from 127.0.0.1:19091 to
the configured relay, using upstream DTLS-SRTP over VK TURN/TCP. It listens ONLY
on 127.0.0.1:19090 and sends replies ONLY to 127.0.0.1:19091. No first-sender latch.
The sing-box WireGuard endpoint must use listen_port 19091 and peer port 19090.
This is not a security boundary against other programs on this same Windows PC;
WireGuard authentication/encryption remains required at both ends.

Commands (absolute local paths required):
  kz-vk-transport.exe check -config C:\PrivateFolder\transport.json
  kz-vk-transport.exe run -config C:\PrivateFolder\transport.json
  kz-vk-transport.exe keygen -out C:\PrivateFolder\new-wireguard-key.json
No arguments prints usage without starting anything. check is offline-only:
it validates schema/paths/credentials but opens no socket and never starts Proxy.
run is the only network command. Ctrl+C ends only this helper's transport/sockets.
Bootstrap has a 30-second deadline. Number of connections must be 1..10; begin at 1.
No automatic run, installer, service, route or GUI integration is included.

Config schema (replace placeholders; this example intentionally cannot run):
{
  "version": 1,
  "listen": "127.0.0.1:19090",
  "client": "127.0.0.1:19091",
  "server": "YOUR_PUBLIC_IPV4:56001",
  "vk_call_url": "https://vk.ru/call/join/YOUR_PRIVATE_INVITE",
  "num_conns": 1,
  "credential_mode": "manual-file",
  "credentials_file": "C:\\PrivateFolder\\turn-credentials.json"
}

Manual credential file schema:
{
  "username": "TEMPORARY_TURN_USERNAME",
  "password": "TEMPORARY_TURN_PASSWORD",
  "address": "PUBLIC_TURN_IPV4:3478",
  "expires_at": "2030-01-01T00:00:00Z"
}
Use the real expiry, not this example. Credentials must have more than 60 seconds
remaining. Hostnames/private IPs are deliberately rejected in manual relay files.
The exclusive credential callback reloads this file when a fresh credential is
needed. A bad/expired file NEVER triggers API fallback or browser/cookie access.

Optional user-explicit anonymous authentication:
  "credential_mode": "anonymous-link",
  "allow_anonymous_link": true
In that mode OMIT credentials_file. Only explicit run may call the VK anonymous
call API; no browser cookies/passwords are read. Automatic captcha solving is
always disabled. A challenge requires the user to complete authentication; the
helper returns manual_authentication_required and does not expose tokens/URLs.
No credential persistence/cache or raw upstream logging is enabled.

Status is one JSON object per stdout line. transport_ready means an upstream
transport connection is established, NOT that VPN egress, DNS, leak protection,
or whitelist traversal has been verified. ActiveConns and byte counters only
describe this component. No raw upstream error strings or invite/key/credentials
are written to stdout/stderr. Keep invitation/config/credential files private.

keygen creates a new file exclusively with mode 0600 and never overwrites. On
Windows the containing folder MUST already have a private ACL; Go mode 0600 does
not create that ACL. Choose a non-cloud-synced folder. Only the public key is
returned in JSON on stdout. The private key is written solely to the new file.

Initial staged tests must keep the ordinary VPN running and all existing routes
unchanged. That only tests transport THROUGH the current internet/VPN path; it
does NOT prove operation during Yota restrictions. Actual restricted-network and
leak/failover tests require a separate controlled stage with Claude safely closed.

Offline checks: go test ./cmd/kz-vk-transport
Only fake transports and local loopback sockets are used by these tests. No VK
API, public server, active VPN process or route is touched. A fixed loopback test
port already in use causes that one test to skip, never a process termination.
