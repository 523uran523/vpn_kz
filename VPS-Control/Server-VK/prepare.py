"""Create a root-only staging folder. Does not open ports or start any service."""
import argparse
import json
from pathlib import Path
import re
import shutil
import urllib.request

from common import *


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client-public-key-file", required=True)
    parser.add_argument("--prepare-only", action="store_true", required=True)
    args = parser.parse_args()
    baseline = inspect_baseline()
    if STAGE.exists() or STAGE.is_symlink():
        fail("Staging already exists; preserve it and review instead of overwriting keys.")
    # Input is only a public key. A client private key must never be uploaded.
    keyfile = Path(args.client_public_key_file)
    if keyfile.is_symlink() or not keyfile.is_file() or keyfile.stat().st_size > 128:
        fail("Expected small regular public-key file.")
    client_public = public_key(keyfile.read_text(encoding="ascii").strip())
    STAGE.mkdir(mode=0o700)
    (STAGE / "bin").mkdir(mode=0o700)
    write_json(STAGE / "before.json", baseline)
    shutil.copy2("/usr/bin/sing-box", STAGE / "bin/sing-box")
    pinned_file(STAGE / "bin/sing-box", SB_HASH)
    # Download only the immutable-tag asset; no latest endpoint and no curl | shell.
    with urllib.request.urlopen(RELAY_URL, timeout=60) as response:
        with (STAGE / "bin/relay").open("xb") as target:
            total = 0
            while chunk := response.read(1024 * 1024):
                total += len(chunk)
                if total > 64 * 1024 * 1024:
                    fail("Relay download exceeds conservative size limit.")
                target.write(chunk)
    pinned_file(STAGE / "bin/relay", RELAY_HASH)
    (STAGE / "bin/relay").chmod(0o700)
    # Captured in memory; neither private key nor raw output reaches a terminal/log.
    output = run(STAGE / "bin/sing-box", "generate", "wg-keypair")
    private_match = re.search(r"(?im)^PrivateKey:\s*(\S+)\s*$", output)
    public_match = re.search(r"(?im)^PublicKey:\s*(\S+)\s*$", output)
    if not private_match or not public_match:
        fail("Unexpected key generator format; raw output suppressed.")
    private = public_key(private_match.group(1))
    server_public = public_key(public_match.group(1))
    write_json(STAGE / "backend.json", backend_config(private, client_public))
    run(STAGE / "bin/sing-box", "check", "-c", STAGE / "backend.json", quiet=True)
    for kind in ("backend", "relay"):
        (STAGE / ("kz-vk-" + kind + ".service")).write_text(service_text(kind), encoding="utf-8")
    # systemd-analyze verify checks the final ExecStart paths, which deliberately do
    # not exist during staging. Verify units only after isolated binaries are copied.
    write_json(STAGE / "client-public.json", {"server_ip": SERVER_IP,
        "relay_port": RELAY_PORT, "server_public_key": server_public,
        "client_address": "10.77.77.2/32", "client_dns": "1.1.1.1", "mtu": 1280,
        "transport": "dtls-srtp", "release": "srtp-build440", "commit": RELAY_COMMIT,
        "note": "Public parameters only; not a complete client profile or proof of connectivity."})
    manifest = {str(p.relative_to(STAGE)): digest(p) for p in STAGE.rglob("*") if p.is_file()}
    write_json(STAGE / "manifest.json", manifest)
    assert_existing_untouched(baseline)
    if run("ufw", "show", "added") != baseline["ufw_added"]:
        fail("Firewall changed during preparation; staged plan needs manual review.")
    print("PREPARED_ONLY. No service started, no firewall rule added. Root-only folder: " + str(STAGE))


if __name__ == "__main__":
    safe_main(main)
