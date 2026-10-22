"""Verify an already-running isolated deployment and reconcile audit markers only.

No service start/stop/restart, firewall edit, package install or route change occurs.
This exists for a post-start verification failure, NOT as a replacement installer.
"""
import argparse
import json
import os
from pathlib import Path
import re

from common import *


def check_marker(path, required=False):
    if path.exists() or path.is_symlink():
        regular_root_file(path)
        if path.stat().st_size != 0:
            fail("Audit marker must be empty: " + path.name)
    elif required:
        fail("Required audit marker missing: " + path.name)


def verify_listener(text, pid, port, kind):
    rows = [line for line in text.splitlines() if line.strip()]
    if not rows:
        fail("Expected isolated listener is absent.")
    allowed = ({SERVER_IP + ":" + str(port)} if kind == "relay" else
               {"0.0.0.0:" + str(port), "[::]:" + str(port), "*:" + str(port)})
    for row in rows:
        fields = row.split()
        if len(fields) < 5 or fields[3] not in allowed:
            fail("Unexpected isolated listener address.")
        owners = set(re.findall(r"\bpid=(\d+)", row))
        if owners != {pid}:
            fail("Isolated listener ownership does not match its systemd unit.")


def verify_service(kind, port):
    name = "kz-vk-" + kind + ".service"
    run("systemctl", "is-active", "--quiet", name, quiet=True)
    pid = run("systemctl", "show", name, "-p", "MainPID", "--value").strip()
    if not pid.isdigit() or int(pid) <= 0:
        fail("Expected isolated service has no MainPID.")
    binary = APP / "bin" / ("sing-box" if kind == "backend" else "relay")
    if os.readlink("/proc/" + pid + "/exe") != str(binary):
        fail("Isolated service executable path does not match pinned deployment.")
    command = Path("/proc/" + pid + "/cmdline").read_bytes().rstrip(b"\0").split(b"\0")
    args = [part.decode("utf-8") for part in command]
    expected = ([str(binary), "run", "-c", "/run/credentials/" + name + "/backend.json"]
                if kind == "backend" else [str(binary), "-srtp", "-listen", SERVER_IP + ":" + str(RELAY_PORT),
                                           "-connect", "127.0.0.1:" + str(BACKEND_PORT)])
    if args != expected:
        fail("Running isolated service arguments differ from the reviewed unit.")
    verify_listener(run("ss", "-H", "-lnup", "sport", "=", ":" + str(port)), pid, port, kind)
    return pid


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--confirm", required=True)
    args = parser.parse_args()
    if args.confirm != "VERIFY-EXISTING-VK-56001":
        fail("Explicit verification/reconciliation confirmation is required.")
    require_root()
    for directory in (APP, APP / "bin", CONF, STAGE, STATE):
        root_directory_chain(directory)
    for directory in (CONF, STAGE, STATE):
        if directory.stat().st_mode & 0o077:
            fail("Secret/state directory is not root-only.")
    allowed_state = {"ownership.json", "before.json", "rule-intent", "rule-added", "installed"}
    if any(path.name not in allowed_state for path in STATE.iterdir()):
        fail("Unknown deployment state file; manual review required.")
    for flag in ("rule-intent", "rule-added", "installed"):
        check_marker(STATE / flag, required=(flag == "rule-intent"))
    for file in (STATE / "ownership.json", STATE / "before.json", STAGE / "manifest.json"):
        regular_root_file(file)
    ownership = json.loads((STATE / "ownership.json").read_text(encoding="utf-8"))
    if ownership.get("units") != list(UNITS) or ownership.get("rule") != firewall_rule() or ownership.get("rule_marker") != RULE_MARKER:
        fail("Deployment ownership does not match reviewed scope.")
    backup = Path(ownership.get("backup", ""))
    if not re.fullmatch(r"/var/backups/kz-vk-before-\d{8}T\d{6}Z", str(backup)):
        fail("Unexpected backup path.")
    root_directory_chain(backup)
    regular_root_file(backup / "baseline.json")
    before = json.loads((STATE / "before.json").read_text(encoding="utf-8"))
    if json.loads((backup / "baseline.json").read_text(encoding="utf-8")) != before:
        fail("Deployment baseline differs from protected backup.")
    manifest = json.loads((STAGE / "manifest.json").read_text(encoding="utf-8"))
    if set(manifest) != {"before.json", "bin/sing-box", "bin/relay", "backend.json", "client-public.json", *UNITS}:
        fail("Unexpected staging manifest contents.")
    for name, expected_hash in manifest.items():
        pinned_file(STAGE / name, expected_hash)
    pinned_file(APP / "bin/sing-box", SB_HASH)
    pinned_file(APP / "bin/relay", RELAY_HASH)
    pinned_file(STAGE / "bin/sing-box", SB_HASH)
    pinned_file(STAGE / "bin/relay", RELAY_HASH)
    pinned_file(CONF / "backend.json", manifest["backend.json"])
    config = json.loads((CONF / "backend.json").read_text(encoding="utf-8"))
    endpoint = config["endpoints"][0]
    if config != backend_config(endpoint["private_key"], endpoint["peers"][0]["public_key"]):
        fail("Backend configuration differs from reviewed restricted template.")
    for kind in ("backend", "relay"):
        name = "kz-vk-" + kind + ".service"
        for unit_file in (STAGE / name, UNIT_DIR / name):
            regular_root_file(unit_file)
            if unit_file.read_text(encoding="utf-8") != service_text(kind):
                fail("Isolated unit differs from reviewed template.")
    assert_existing_untouched(json.loads((STAGE / "before.json").read_text(encoding="utf-8")))
    assert_existing_untouched(before)
    rules = run("ufw", "show", "added")
    if relay_rule_state(rules) != "present":
        fail("Expected exact relay rule is absent.")
    assert_firewall_baseline(rules, before["ufw_added"], allow_own=True)
    status = run("ufw", "status", "verbose")
    if "Status: active" not in status or "deny (incoming)" not in status:
        fail("Expected active incoming-deny UFW policy is absent.")
    if not re.search(r"(?m)^IPV6=yes\s*$", Path("/etc/default/ufw").read_text(encoding="utf-8")):
        fail("UFW IPv6 filtering must remain enabled.")
    raw_firewall_preflight()
    observed = {kind: verify_service(kind, port) for kind, port in (("backend", BACKEND_PORT), ("relay", RELAY_PORT))}
    # Catch concurrent drift before writing completion markers. No network test here.
    if run("ufw", "show", "added") != rules:
        fail("Firewall changed during verification; no completion marker written.")
    assert_existing_untouched(before)
    for kind, expected_pid in observed.items():
        if run("systemctl", "show", "kz-vk-" + kind + ".service", "-p", "MainPID", "--value").strip() != expected_pid:
            fail("Isolated service changed during verification.")
    for flag in ("rule-added", "installed"):
        marker = STATE / flag
        if not marker.exists():
            marker.touch(exist_ok=False)
    print("ISOLATED_SERVER_RECONCILED. Services/listeners/rule verified; existing VPN unchanged.")
    print("Only local audit markers were written. No service/firewall/route modifications. Client E2E remains unverified.")


if __name__ == "__main__":
    safe_main(main)
