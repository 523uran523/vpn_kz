"""Isolated, deliberately narrow KZ VK server deployment helpers (Python stdlib)."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import stat
import subprocess
import sys

SERVER_IP = "212.19.134.251"
RELAY_PORT = 56001
BACKEND_PORT = 51888
APP = Path("/opt/kz-vk-tunnel")
CONF = Path("/etc/kz-vk-tunnel")
STAGE = Path("/var/lib/kz-vk-staging")
STATE = Path("/var/lib/kz-vk-deployment")
UNIT_DIR = Path("/etc/systemd/system")
UNITS = ("kz-vk-backend.service", "kz-vk-relay.service")
RULE_MARKER = "kz-vk-srtp-v1"
SB_HASH = "f766eb1d1733940b332cc65f38f899c6b5392c3f9e4a35d424da2d469510236e"
RELAY_HASH = "52aecde3b7b161789c6275abbba775a98600b786305ddb02c1880db10dae734c"
RELAY_COMMIT = "841ad828fd0632e623b0b9ab02ba56c28ff678ab"
RELAY_URL = "https://github.com/anton48/vk-turn-proxy/releases/download/srtp-build440/server-linux-amd64"


def fail(message):
    raise RuntimeError(message)


def run(*args, quiet=False):
    result = subprocess.run(list(map(str, args)), capture_output=True, text=True,
                            env={**os.environ, "LC_ALL": "C", "LANG": "C",
                                 "PATH": "/usr/sbin:/usr/bin:/sbin:/bin"})
    if result.returncode:
        # Never reproduce subprocess output: WireGuard startup errors can contain keys.
        fail("Command failed: " + str(args[0]) + " (exit " + str(result.returncode) + ")")
    return "" if quiet else result.stdout


def require_root():
    if sys.version_info < (3, 11):
        fail("Python 3.11 or newer is required; nothing will be installed automatically.")
    if sys.platform != "linux" or os.geteuid() != 0:
        fail("This command requires Linux root. No privilege escalation is attempted.")
    os.umask(0o077)
    script_dir = Path(__file__).absolute().parent
    root_directory_chain(script_dir)
    for file in script_dir.glob("*.py"):
        regular_root_file(file)
    for path in (APP.parent, CONF.parent, STAGE.parent, STATE.parent, UNIT_DIR, Path("/var/backups")):
        root_directory_chain(path)


def root_directory_chain(path):
    path = Path(path).absolute()
    for part in (path, *path.parents):
        info = part.lstat()
        if not stat.S_ISDIR(info.st_mode) or info.st_uid != 0 or info.st_mode & 0o022:
            fail("Expected root-owned non-writable directory: " + str(part))


def capacity_preflight():
    for path in (Path("/var/lib"), Path("/var/backups"), Path("/opt"), Path("/etc")):
        info = os.statvfs(path)
        if info.f_bavail * info.f_frsize < 256 * 1024 * 1024 or info.f_favail < 1024:
            fail("At least 256 MiB and 1024 free inodes are required on " + str(path))


def digest(path):
    with Path(path).open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def regular_root_file(path):
    path = Path(path).absolute()
    root_directory_chain(path.parent)
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_mode & 0o022:
        fail("Expected root-owned non-writable regular file: " + str(path))


def pinned_file(path, expected):
    regular_root_file(path)
    if digest(path) != expected:
        fail("Pinned SHA-256 mismatch: " + str(path))


def write_json(path, value):
    with Path(path).open("x", encoding="utf-8") as file:
        json.dump(value, file, indent=2)
        file.write("\n")


def public_key(value):
    try:
        raw = base64.b64decode(value, validate=True)
    except (ValueError, TypeError):
        fail("Invalid WireGuard public key")
    if len(raw) != 32 or raw == bytes(32):
        fail("Invalid WireGuard public key length/value")
    return value


def backend_config(private, client_public):
    # system:false makes this a userspace endpoint, not a host WireGuard interface.
    # Endpoint traffic for its own subnet can be mapped to loopback by sing-box;
    # reject private/loopback destinations before the final internet route.
    return {
        "log": {"disabled": True},
        "endpoints": [{"type": "wireguard", "tag": "wg-vk", "system": False,
            "mtu": 1280, "address": ["10.77.77.1/32"], "listen_port": BACKEND_PORT,
            "private_key": private, "workers": 1,
            "peers": [{"public_key": client_public,
                       "allowed_ips": ["10.77.77.2/32"]}]}],
        "outbounds": [{"type": "direct", "tag": "internet"}],
        "route": {"rules": [
            {"ip_is_private": True, "action": "reject"},
            {"ip_cidr": [SERVER_IP + "/32", "0.0.0.0/8", "100.64.0.0/10",
                          "169.254.0.0/16", "224.0.0.0/4", "240.0.0.0/4", "::/0"],
             "action": "reject"}], "final": "internet"}}


def service_text(kind):
    common = """Restart=on-failure
RestartSec=5
TimeoutStopSec=5
DynamicUser=yes
NoNewPrivileges=yes
CapabilityBoundingSet=
AmbientCapabilities=
PrivateTmp=yes
PrivateDevices=yes
ProtectSystem=strict
ProtectHome=yes
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectControlGroups=yes
RestrictNamespaces=yes
RestrictSUIDSGID=yes
LockPersonality=yes
RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK
UMask=0077
TasksMax=64
MemoryMax=256M
CPUQuota=50%
LimitNOFILE=4096
StandardOutput=null
StandardError=null
"""
    unit = "[Unit]\nDescription=Isolated KZ VK " + kind + "\nAfter=network-online.target\nWants=network-online.target\nStartLimitIntervalSec=60\nStartLimitBurst=3\n"
    if kind == "relay":
        unit += "Requires=kz-vk-backend.service\nAfter=kz-vk-backend.service\n"
    unit += "\n[Service]\nType=simple\n"
    if kind == "backend":
        unit += "LoadCredential=backend.json:/etc/kz-vk-tunnel/backend.json\n"
        unit += "ExecStart=/opt/kz-vk-tunnel/bin/sing-box run -c ${CREDENTIALS_DIRECTORY}/backend.json\n"
    else:
        unit += "ExecStart=/opt/kz-vk-tunnel/bin/relay -srtp -listen " + SERVER_IP + ":" + str(RELAY_PORT) + " -connect 127.0.0.1:" + str(BACKEND_PORT) + "\n"
    return unit + common + "\n[Install]\nWantedBy=multi-user.target\n"


def firewall_rule(delete=False):
    args = ["ufw"]
    if delete:
        args += ["--force", "delete"]
    return args + ["allow", "in", "proto", "udp", "from", "any", "to", SERVER_IP,
                   "port", str(RELAY_PORT), "comment", RULE_MARKER]


def ufw_commands(text):
    try:
        return [shlex.split(line) for line in text.splitlines() if line.startswith("ufw ")]
    except ValueError:
        fail("Unable to parse UFW rules safely.")


def baseline_ufw_rules(text):
    for words in ufw_commands(text):
        # UFW comments are metadata, never permissions. Parse rather than shell-evaluate.
        if "comment" in words:
            index = words.index("comment")
            if len(words) != index + 2:
                fail("Unexpected UFW comment syntax.")
            words = words[:index]
        if len(words) == 4 and words[2] == "in":
            words = words[:2] + words[3:]
        if len(words) != 3 or words[:2] != ["ufw", "allow"] or words[2] not in ("22", "22/tcp", "443", "443/tcp"):
            fail("Unexpected existing UFW rule; manual review required.")


def exact_relay_command(words):
    if words[:2] != ["ufw", "allow"]:
        return False
    rest = words[2:]
    if rest[:1] == ["in"]:
        rest = rest[1:]
    expected = {"proto": "udp", "to": SERVER_IP,
                "port": str(RELAY_PORT), "comment": RULE_MARKER}
    # `ufw show added` omits the default inbound direction and `from any`.
    # Accept only their exact semantic defaults, never a different source/scope.
    if len(rest) not in (8, 10):
        return False
    pairs = list(zip(rest[::2], rest[1::2]))
    if len({key for key, value in pairs}) != len(pairs):
        return False
    values = dict(pairs)
    if "from" in values:
        if values.pop("from") != "any":
            return False
    return values == expected


def relay_rule_state(text):
    candidates = [words for words in ufw_commands(text) if RULE_MARKER in " ".join(words)]
    if not candidates:
        return "absent"
    if len(candidates) != 1 or not exact_relay_command(candidates[0]):
        fail("Firewall marker collision or changed rule; manual review required.")
    return "present"


def verify_rule_ownership(rule_state, intent_exists, added_exists):
    if (added_exists or rule_state == "present") and not intent_exists:
        fail("Firewall rule/flag exists without deployment rule-intent; manual review required.")


def assert_firewall_baseline(current, baseline, allow_own=False):
    """Unknown rule changes, including a removed/changed marker, must block rollback.

    Only the exact owned rule may differ from the saved known-good rule list.
    This is intentionally conservative: even unrelated new administrator rules
    require manual review rather than a misleading rollback-complete claim.
    """
    rules = ufw_commands(current)
    if allow_own:
        relay_rule_state(current)  # Reject duplicate or edited marker first.
        rules = [words for words in rules if not exact_relay_command(words)]
    if rules != ufw_commands(baseline):
        fail("Firewall differs from saved baseline beyond the exact owned rule; manual rollback review required.")


def port_spec_contains(spec, port):
    for part in spec.split(","):
        if ":" in part:
            edges = part.split(":")
            if len(edges) != 2 or any(edge and not edge.isdigit() for edge in edges):
                return None
            if int(edges[0] or 0) <= port <= int(edges[1] or 65535):
                return True
        elif part.isdigit():
            if int(part) == port:
                return True
        else:
            return None
    return False


def accept_excludes_new_external_backend(words):
    def positive(option):
        if words.count(option) != 1:
            return None
        index = words.index(option)
        if index + 1 >= len(words) or (index > 0 and words[index - 1] == "!") or words[index + 1] == "!":
            return None
        return words[index + 1]
    if positive("-i") == "lo":
        return True
    protocol = positive("-p")
    if protocol in ("tcp", "icmp", "ipv6-icmp", "icmpv6", "58", "1", "6"):
        return True
    for option in ("--ctstate", "--state"):
        states = positive(option)
        if states and set(states.split(",")).issubset({"ESTABLISHED", "RELATED", "INVALID"}):
            return True
    for option in ("--dport", "--dports", "--destination-port", "--destination-ports"):
        ports = positive(option)
        if ports is not None and port_spec_contains(ports, BACKEND_PORT) is False:
            return True
    return False


def backend_firewall_guard(raw, prefix="ufw"):
    """Conservative proof for NEW non-loopback UDP51888 in the filter INPUT graph.

    Does not implement a permissive generic iptables emulator. Unknown hook chains,
    targets or potentially accepting paths fail closed and require human review.
    """
    chains, policies = {}, {}
    if raw.splitlines().count("*filter") != 1 or raw.splitlines().count("COMMIT") != 1:
        fail("Expected exactly one complete filter table.")
    for line in raw.splitlines():
        if line.startswith(":"):
            words = shlex.split(line)
            if len(words) != 3:
                fail("Unexpected filter chain declaration.")
            chains[words[0][1:]] = []
            policies[words[0][1:]] = words[1]
        elif line.startswith("-A "):
            words = shlex.split(line)
            if words[1] not in chains:
                fail("Unknown filter chain.")
            chains[words[1]].append(words[2:])
    if policies.get("INPUT") != "DROP":
        fail("Raw INPUT policy must be DROP for both address families.")
    hooks = [prefix + suffix for suffix in ("-before-logging-input", "-before-input", "-after-input",
              "-after-logging-input", "-reject-input", "-track-input")]
    if chains.get("INPUT") != [["-j", hook] for hook in hooks]:
        fail("Non-stock INPUT hooks; cannot prove backend port isolation.")
    visited, pending = set(), list(hooks)
    while pending:
        name = pending.pop()
        if name in visited:
            continue
        visited.add(name)
        if not name.startswith(prefix + "-") or name not in chains:
            fail("Non-UFW reachable chain; manual firewall review required.")
        for words in chains[name]:
            if words.count("-j") != 1 or "-g" in words:
                fail("Unsupported filter control flow.")
            index = words.index("-j")
            if index + 1 >= len(words):
                fail("Malformed filter target.")
            target = words[index + 1]
            if target == "ACCEPT":
                if not accept_excludes_new_external_backend(words):
                    fail("A reachable filter ACCEPT may expose UDP51888.")
            elif target in ("DROP", "REJECT", "RETURN", "LOG", "NFLOG"):
                continue
            elif target.startswith(prefix + "-"):
                pending.append(target)
            else:
                fail("Unsupported reachable filter target; manual review required.")


def raw_firewall_preflight():
    for executable, prefix in (("iptables-save", "ufw"), ("ip6tables-save", "ufw6")):
        backend_firewall_guard(run(executable, "-t", "filter"), prefix)


def inspect_baseline():
    """Read-only preflight. Narrow enough to abort when the known host has drifted."""
    require_root()
    capacity_preflight()
    pinned_file("/usr/bin/sing-box", SB_HASH)
    addresses = json.loads(run("ip", "-j", "address", "show"))
    if not any(a.get("local") == SERVER_IP for i in addresses for a in i.get("addr_info", [])):
        fail("This is not the expected Kazakhstan host.")
    status = run("ufw", "status", "verbose")
    if "Status: active" not in status or "deny (incoming)" not in status:
        fail("UFW must already be active with default incoming deny.")
    defaults = Path("/etc/default/ufw").read_text(encoding="utf-8")
    if not re.search(r"(?m)^IPV6=yes\s*$", defaults):
        fail("UFW IPv6 filtering must already be enabled.")
    # Only the previously observed SSH/HTTPS rules are acceptable before install.
    # A third party may have added broad allows; do not guess their safety.
    rules = run("ufw", "show", "added")
    baseline_ufw_rules(rules)
    raw_firewall_preflight()
    for port in (RELAY_PORT, BACKEND_PORT):
        if run("ss", "-H", "-lntu", "sport", "=", ":" + str(port)).strip():
            fail("Planned port is already occupied: " + str(port))
    for path in (APP, CONF, STATE, *(UNIT_DIR / n for n in UNITS)):
        if path.exists() or path.is_symlink():
            fail("Existing deployment path refused: " + str(path))
    active = run("systemctl", "is-active", "sing-box.service").strip()
    pid = run("systemctl", "show", "sing-box.service", "-p", "MainPID", "--value").strip()
    if active != "active" or not pid.isdigit() or int(pid) <= 0:
        fail("Existing VPN is not healthy before staging.")
    return {"sing_box_pid": pid,
            "routes_v4": run("ip", "-j", "route", "show", "table", "all"),
            "routes_v6": run("ip", "-6", "-j", "route", "show", "table", "all"),
            "ufw_status": status, "ufw_added": rules,
            "sing_box_hash": SB_HASH, "server_ip": SERVER_IP}


def assert_existing_untouched(before):
    pid = run("systemctl", "show", "sing-box.service", "-p", "MainPID", "--value").strip()
    if pid != before["sing_box_pid"] or run("systemctl", "is-active", "sing-box.service").strip() != "active":
        fail("Existing sing-box process changed; investigate. It was not restarted by this package.")
    pinned_file("/usr/bin/sing-box", SB_HASH)
    for key, command in (("routes_v4", ["ip", "-j", "route", "show", "table", "all"]),
                         ("routes_v6", ["ip", "-6", "-j", "route", "show", "table", "all"])):
        # Route-cache expiry is not a meaningful topology change.
        normalize = lambda text: [{k: v for k, v in r.items() if k not in ("expires", "cache")}
                                  for r in json.loads(text)]
        if normalize(run(*command)) != normalize(before[key]):
            fail("Host routes changed during operation; manual review required.")


def safe_main(function):
    try:
        function()
    except Exception as error:
        # Only our exception text contains safe summaries; avoid dump of config/keys.
        print("FAILED: " + (str(error) if isinstance(error, RuntimeError) else type(error).__name__), file=sys.stderr)
        sys.exit(1)
