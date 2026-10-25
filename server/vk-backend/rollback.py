"""Stop/remove only this package's services and exact firewall rule; preserve all files."""
import argparse
from datetime import datetime, timezone
import json
import shutil

from common import *


def archive_entries():
    return [(APP, "opt-kz-vk-tunnel"), (CONF, "etc-kz-vk-tunnel"),
            *((UNIT_DIR / name, name) for name in UNITS), (STATE, "deployment-state")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--confirm", required=True)
    args = parser.parse_args()
    if args.confirm != "ROLLBACK-ISOLATED-VK-56001":
        fail("Explicit rollback confirmation phrase is required.")
    require_root()
    regular_root_file(STATE / "ownership.json")
    regular_root_file(STATE / "before.json")
    ownership = json.loads((STATE / "ownership.json").read_text(encoding="utf-8"))
    baseline = json.loads((STATE / "before.json").read_text(encoding="utf-8"))
    if ownership.get("units") != list(UNITS) or ownership.get("rule") != firewall_rule():
        fail("Deployment ownership does not match this package.")
    intent, added_flag = STATE / "rule-intent", STATE / "rule-added"
    for flag in (intent, added_flag):
        if flag.exists() or flag.is_symlink():
            regular_root_file(flag)
    current_added = run("ufw", "show", "added")
    current_rule = relay_rule_state(current_added)
    verify_rule_ownership(current_rule, intent.exists(), added_flag.exists())
    assert_firewall_baseline(current_added, baseline["ufw_added"], allow_own=True)
    for kind in ("backend", "relay"):
        path = UNIT_DIR / ("kz-vk-" + kind + ".service")
        if path.exists():
            regular_root_file(path)
            if path.read_text(encoding="utf-8") != service_text(kind):
                fail("Unit was edited after deployment. Refuse automatic rollback.")
    archive = Path("/var/backups") / ("kz-vk-rollback-" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ"))
    moves = archive_entries()
    if archive.exists() or archive.is_symlink() or len({name for _, name in moves}) != len(moves):
        fail("Rollback archive collision; nothing stopped.")
    for path, name in moves:
        if path.exists() or path.is_symlink():
            if path.is_dir() and not path.is_symlink():
                root_directory_chain(path)
            else:
                regular_root_file(path)
    existing_pid = run("systemctl", "show", "sing-box.service", "-p", "MainPID", "--value").strip()
    # Reverse dependency order; never stop sing-box.service or kill processes by name.
    for name in reversed(UNITS):
        if (UNIT_DIR / name).exists():
            run("systemctl", "stop", name, quiet=True)
            run("systemctl", "disable", name, quiet=True)
    # Re-read after service stop to catch concurrent edits before deleting anything.
    current_added = run("ufw", "show", "added")
    current_rule = relay_rule_state(current_added)
    assert_firewall_baseline(current_added, baseline["ufw_added"], allow_own=True)
    if current_rule == "present":
        if not intent.exists():
            fail("Marked rule appeared without ownership; manual review required.")
        run(*firewall_rule(delete=True), quiet=True)
    after_added = run("ufw", "show", "added")
    if relay_rule_state(after_added) != "absent":
        fail("Firewall deletion not verified. Partial rollback; files retained.")
    assert_firewall_baseline(after_added, baseline["ufw_added"])
    raw_firewall_preflight()
    archive.mkdir(mode=0o700)
    for path, name in moves:
        if path.exists():
            destination = archive / name
            if destination.exists() or destination.is_symlink():
                fail("Archive destination unexpectedly exists; partial rollback.")
            shutil.move(str(path), str(destination))
    run("systemctl", "daemon-reload", quiet=True)
    if run("systemctl", "show", "sing-box.service", "-p", "MainPID", "--value").strip() != existing_pid:
        fail("Existing VPN PID changed during rollback; review required. No completion claim.")
    print("ROLLBACK_COMPLETE. No files deleted; preserved root-only at " + str(archive))
    print("The working sing-box.service, its configuration, routes and firewall defaults were not changed.")


if __name__ == "__main__":
    safe_main(main)
