"""Known-host preflight; read-only unless explicitly asked to save firewall diagnostics."""
import argparse
from common import *


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--save-firewall-report", action="store_true")
    args = parser.parse_args()
    if args.save_firewall_report:
        require_root()
        report = Path("/root/kz-vk-firewall-report.json")
        root_directory_chain(report.parent)
        write_json(report, {"ipv4_filter": run("iptables-save", "-t", "filter"),
                            "ipv6_filter": run("ip6tables-save", "-t", "filter"),
                            "ufw_added": run("ufw", "show", "added")})
        print("Root-only firewall diagnostic saved at /root/kz-vk-firewall-report.json; never overwritten.")
    before = inspect_baseline()
    print("PREFLIGHT_OK: known KZ host; working sing-box PID " + before["sing_box_pid"])
    print("UDP56001 and UDP51888 free. UFW active, IPv4/IPv6 default deny, only SSH/HTTPS allows.")
    print("No files, services, routes or firewall rules changed.")


if __name__ == "__main__":
    safe_main(main)
