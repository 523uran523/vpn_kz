"""Apply only the reviewed isolated deployment; an explicit apply phrase is required."""
import argparse
from datetime import datetime, timezone
import json
import shutil
import time

from common import *


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--confirm", required=True)
    args = parser.parse_args()
    if args.confirm != "INSTALL-ISOLATED-VK-56001":
        fail("Explicit action-time confirmation phrase is required.")
    baseline = inspect_baseline()
    regular_root_file(STAGE / "manifest.json")
    if STAGE.stat().st_uid != 0 or STAGE.stat().st_mode & 0o077:
        fail("Staging must be root-only.")
    manifest = json.loads((STAGE / "manifest.json").read_text(encoding="utf-8"))
    required = {"before.json", "bin/sing-box", "bin/relay", "backend.json",
                "client-public.json", *UNITS}
    if set(manifest) != required:
        fail("Unexpected staging manifest contents.")
    for name, expected in manifest.items():
        pinned_file(STAGE / name, expected)
    staged_before = json.loads((STAGE / "before.json").read_text(encoding="utf-8"))
    assert_existing_untouched(staged_before)
    if baseline["ufw_added"] != staged_before["ufw_added"] or baseline["ufw_status"] != staged_before["ufw_status"]:
        fail("Firewall changed since preparation. Review the new state; do not apply a stale plan.")
    pinned_file(STAGE / "bin/sing-box", SB_HASH)
    pinned_file(STAGE / "bin/relay", RELAY_HASH)
    config = json.loads((STAGE / "backend.json").read_text(encoding="utf-8"))
    endpoint = config["endpoints"][0]
    expected = backend_config(endpoint["private_key"], endpoint["peers"][0]["public_key"])
    if config != expected or any((STAGE / ("kz-vk-" + kind + ".service")).read_text(encoding="utf-8") != service_text(kind)
                                 for kind in ("backend", "relay")):
        fail("Prepared configuration differs from the reviewed restricted template.")
    run(STAGE / "bin/sing-box", "check", "-c", STAGE / "backend.json", quiet=True)
    backup = Path("/var/backups") / ("kz-vk-before-" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ"))
    try:
        backup.mkdir(mode=0o700)
        write_json(backup / "baseline.json", baseline)
        shutil.copytree("/etc/ufw", backup / "ufw", symlinks=True)
        shutil.copy2("/etc/default/ufw", backup / "ufw-defaults")
        # Never automatically restore this snapshot: other rules may be added later.
        STATE.mkdir(mode=0o700)
        write_json(STATE / "ownership.json", {"backup": str(backup), "rule": firewall_rule(),
                                            "rule_marker": RULE_MARKER, "units": list(UNITS)})
        write_json(STATE / "before.json", baseline)
        (APP / "bin").mkdir(mode=0o755, parents=True)
        APP.chmod(0o755)
        (APP / "bin").chmod(0o755)
        for name in ("sing-box", "relay"):
            shutil.copy2(STAGE / "bin" / name, APP / "bin" / name)
            (APP / "bin" / name).chmod(0o755)
        CONF.mkdir(mode=0o700)
        shutil.copy2(STAGE / "backend.json", CONF / "backend.json")
        (CONF / "backend.json").chmod(0o600)
        for name in UNITS:
            shutil.copy2(STAGE / name, UNIT_DIR / name)
            (UNIT_DIR / name).chmod(0o644)
        run("systemd-analyze", "verify", *(UNIT_DIR / n for n in UNITS), quiet=True)
        run("systemctl", "daemon-reload", quiet=True)
        run("systemctl", "start", UNITS[0], quiet=True)
        time.sleep(2)
        run("systemctl", "is-active", "--quiet", UNITS[0], quiet=True)
        if not run("ss", "-H", "-lnu", "sport", "=", ":" + str(BACKEND_PORT)).strip():
            fail("Backend is not listening.")
        run("systemctl", "start", UNITS[1], quiet=True)
        time.sleep(2)
        run("systemctl", "is-active", "--quiet", UNITS[1], quiet=True)
        if not run("ss", "-H", "-lnu", "sport", "=", ":" + str(RELAY_PORT)).strip():
            fail("Relay is not listening.")
        # Only after both new services have started is the single relay port exposed.
        if run("ufw", "show", "added") != baseline["ufw_added"]:
            fail("Firewall rules changed during service startup; no relay rule added.")
        raw_firewall_preflight()
        assert_existing_untouched(baseline)
        (STATE / "rule-intent").touch(exist_ok=False)
        run(*firewall_rule(), quiet=True)
        if relay_rule_state(run("ufw", "show", "added")) != "present":
            fail("New firewall rule was not verified; retain rule-intent for rollback review.")
        raw_firewall_preflight()
        (STATE / "rule-added").touch(exist_ok=False)
        assert_existing_untouched(baseline)
        (STATE / "installed").touch(exist_ok=False)
        print("ISOLATED_SERVER_STARTED. Only relay UDP 56001 opened. Existing VPN unchanged.")
        print("Autostart intentionally not enabled. Client, restricted-network and leak checks are still required.")
    except Exception:
        if (STATE / "ownership.json").exists():
            print("PARTIAL_INSTALL: ownership recorded; use reviewed rollback.py. Do not restart the working VPN.", file=sys.stderr)
        else:
            print("PRE_INSTALL_FILES_ONLY: no new service/firewall action performed. Preserve any partial backup/state files for review.", file=sys.stderr)
        raise


if __name__ == "__main__":
    safe_main(main)
