"""Offline checks only: no SSH, networking, service operations or VPN startup."""
import ast
import base64
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import common
import finish
import rollback


class PackageChecks(unittest.TestCase):
    def test_python_syntax(self):
        for file in Path(__file__).parent.glob("*.py"):
            ast.parse(file.read_text(encoding="utf-8"), filename=str(file))

    def test_units_isolated_unprivileged(self):
        for kind in ("backend", "relay"):
            unit = common.service_text(kind)
            for expected in ("DynamicUser=yes", "NoNewPrivileges=yes", "CapabilityBoundingSet=\n",
                             "ProtectSystem=strict", "StandardError=null", "MemoryMax=256M"):
                self.assertIn(expected, unit)
            self.assertNotIn("ExecStart=/usr/bin/sing-box", unit)
            self.assertNotIn("/etc/sing-box", unit)
        self.assertIn("LoadCredential=backend.json:", common.service_text("backend"))
        self.assertIn("-connect 127.0.0.1:51888", common.service_text("relay"))

    def test_firewall_rule_exact(self):
        self.assertEqual(common.firewall_rule(), ["ufw", "allow", "in", "proto", "udp", "from",
            "any", "to", "212.19.134.251", "port", "56001", "comment", "kz-vk-srtp-v1"])
        self.assertEqual(common.firewall_rule(True)[1:3], ["--force", "delete"])
        self.assertNotIn("51888", common.firewall_rule())

    def test_ufw_comment_parser(self):
        common.baseline_ufw_rules("Added user rules (see 'ufw status' for running firewall):\n"
            "ufw allow 22/tcp comment 'KZ-VPS SSH'\nufw allow 443/tcp comment 'KZ-VPS VLESS'\n")
        for bad in ("ufw allow 51888/udp", "ufw allow from any", "ufw allow 22/tcp extra",
                    "ufw allow 22/tcp comment 'x' trailing", "ufw allow 20:60000/tcp"):
            with self.assertRaises(RuntimeError):
                common.baseline_ufw_rules(bad)

    def test_relay_marker_exact(self):
        good = "ufw allow in proto udp from any to 212.19.134.251 port 56001 comment 'kz-vk-srtp-v1'"
        self.assertEqual(common.relay_rule_state(good), "present")
        self.assertEqual(common.relay_rule_state("ufw allow 22/tcp"), "absent")
        for bad in (good + "\n" + good, good.replace("56001", "51888"),
                    good.replace("proto udp", "proto tcp"), good.replace("from any", "from 1.2.3.4"),
                    good.replace("kz-vk-srtp-v1", "prefix-kz-vk-srtp-v1")):
            with self.assertRaises(RuntimeError):
                common.relay_rule_state(bad)

    def test_ufw_canonical_omitted_defaults(self):
        canonical = "ufw allow to 212.19.134.251 port 56001 proto udp comment 'kz-vk-srtp-v1'"
        self.assertEqual(common.relay_rule_state(canonical), "present")
        self.assertEqual(common.relay_rule_state(canonical.replace("allow to", "allow in to")), "present")
        for bad in (canonical.replace("allow to", "allow out to"),
                    canonical + " from 1.2.3.4", canonical + " from any from any",
                    canonical.replace("212.19.134.251", "any"), canonical.replace("56001", "56001:56002")):
            with self.assertRaises(RuntimeError):
                common.relay_rule_state(bad)

    def test_finish_listener_ownership(self):
        finish.verify_listener('UNCONN 0 0 212.19.134.251:56001 0.0.0.0:* users:(("relay",pid=123,fd=4))',
                               "123", 56001, "relay")
        finish.verify_listener('UNCONN 0 0 *:51888 *:* users:(("sing-box",pid=124,fd=5))',
                               "124", 51888, "backend")
        for row in ('', 'UNCONN 0 0 0.0.0.0:56001 0.0.0.0:* users:(("relay",pid=123,fd=4))',
                    'UNCONN 0 0 212.19.134.251:56001 0.0.0.0:* users:(("other",pid=999,fd=4))'):
            with self.assertRaises(RuntimeError):
                finish.verify_listener(row, "123", 56001, "relay")

    def test_finish_no_service_or_firewall_mutation(self):
        source = (Path(__file__).parent / "finish.py").read_text(encoding="utf-8")
        tree = ast.parse(source)
        for node in ast.walk(tree):
            if isinstance(node, ast.Call) and isinstance(node.func, ast.Name) and node.func.id == "run":
                constants = [arg.value for arg in node.args if isinstance(arg, ast.Constant)]
                if constants and constants[0] == "systemctl":
                    self.assertIn(constants[1], ("show", "is-active"))
                if constants and constants[0] == "ufw":
                    self.assertIn(constants[1], ("show", "status"))
        self.assertNotIn("run(*firewall_rule", source)

    def test_partial_firewall_ownership(self):
        common.verify_rule_ownership("absent", True, False)
        common.verify_rule_ownership("present", True, False)
        common.verify_rule_ownership("absent", True, True)
        for state, intent, added in (("present", False, False), ("absent", False, True)):
            with self.assertRaises(RuntimeError):
                common.verify_rule_ownership(state, intent, added)

    def test_rollback_detects_missing_or_changed_rule_marker(self):
        baseline = "ufw allow 22/tcp comment 'KZ-VPS SSH'\nufw allow 443/tcp comment 'KZ-VPS VLESS'"
        own = "ufw allow in proto udp from any to 212.19.134.251 port 56001 comment 'kz-vk-srtp-v1'"
        common.assert_firewall_baseline(baseline, baseline)
        common.assert_firewall_baseline(baseline + "\n" + own, baseline, allow_own=True)
        changed = (own.replace("kz-vk-srtp-v1", "renamed-comment"),
                   own.split(" comment ")[0], "ufw allow 56001/udp", "ufw allow from any")
        for line in changed:
            for allow_own in (True, False):
                with self.assertRaises(RuntimeError):
                    common.assert_firewall_baseline(baseline + "\n" + line, baseline, allow_own=allow_own)
        with self.assertRaises(RuntimeError):
            common.assert_firewall_baseline(baseline + "\n" + own, baseline, allow_own=False)

    def test_raw_firewall_backend_guard(self):
        for prefix in ("ufw", "ufw6"):
            hooks = [prefix + suffix for suffix in ("-before-logging-input", "-before-input", "-after-input",
                       "-after-logging-input", "-reject-input", "-track-input")]
            raw = "*filter\n:INPUT DROP [0:0]\n" + "".join(":" + h + " - [0:0]\n" for h in hooks)
            raw += "".join("-A INPUT -j " + h + "\n" for h in hooks)
            chain = prefix + "-before-input"
            raw += "-A " + chain + " -i lo -j ACCEPT\n"
            raw += "-A " + chain + " -m conntrack --ctstate RELATED,ESTABLISHED -j ACCEPT\n"
            raw += "-A " + chain + " -p tcp --dport 443 -j ACCEPT\n"
            raw += "-A " + chain + " -p udp --dport 56001 -j ACCEPT\nCOMMIT\n"
            common.backend_firewall_guard(raw, prefix)
            for bad in (raw.replace(":INPUT DROP", ":INPUT ACCEPT"),
                        raw.replace("--dport 56001", "--dport 51888"),
                        raw.replace("--dport 56001", "! --dport 56001"),
                        raw.replace("--dport 56001", "--dport 51000:52000"),
                        raw.replace("--dport 56001", "--dports 80,51888"),
                        raw.replace("-A INPUT -j " + hooks[0], "-A INPUT -j ACCEPT"),
                        raw.replace("RELATED,ESTABLISHED", "NEW,ESTABLISHED")):
                with self.assertRaises(RuntimeError):
                    common.backend_firewall_guard(bad, prefix)

    def test_archive_destinations_distinct(self):
        entries = rollback.archive_entries()
        self.assertEqual(len({name for path, name in entries}), len(entries))
        self.assertIn("opt-kz-vk-tunnel", [name for path, name in entries])
        self.assertIn("etc-kz-vk-tunnel", [name for path, name in entries])

    def test_wireguard_userspace_and_private_destinations(self):
        dummy = base64.b64encode(bytes(range(1, 33))).decode()
        config = common.backend_config(dummy, dummy)
        self.assertIs(config["endpoints"][0]["system"], False)
        self.assertEqual(config["endpoints"][0]["peers"][0]["allowed_ips"], ["10.77.77.2/32"])
        self.assertEqual(config["route"]["rules"][0], {"ip_is_private": True, "action": "reject"})
        self.assertIn("::/0", config["route"]["rules"][1]["ip_cidr"])
        self.assertEqual(config["route"]["final"], "internet")

    def test_public_key_rejections(self):
        for value in ("", "not-a-key", base64.b64encode(bytes(32)).decode()):
            with self.assertRaises(RuntimeError):
                common.public_key(value)

    def test_no_dangerous_system_operations(self):
        scripts = "\n".join((Path(__file__).parent / name).read_text(encoding="utf-8")
                            for name in ("prepare.py", "install.py", "rollback.py", "common.py"))
        for forbidden in ("shell=True", '"iptables",', '"ip6tables",', "sysctl", "apt-get", "NOPASSWD", "ufw reset",
                          "shutil.rmtree", "os.system", "systemctl restart sing-box"):
            self.assertNotIn(forbidden, scripts)

    def test_sing_box_check_no_run(self):
        if len(sys.argv) < 2:
            self.skipTest("Pass a local sing-box executable for syntax/schema validation.")
        engine = Path(sys.argv[1]).resolve(strict=True)
        dummy = base64.b64encode(bytes(range(1, 33))).decode()
        with tempfile.TemporaryDirectory(prefix="kz-vk-config-check-") as directory:
            config_path = Path(directory) / "nonsecret-test-config.json"
            common.write_json(config_path, common.backend_config(dummy, dummy))
            result = subprocess.run([str(engine), "check", "-c", str(config_path)],
                                    capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, "Sing-box check failed; output suppressed.")


if __name__ == "__main__":
    suite = unittest.defaultTestLoader.loadTestsFromTestCase(PackageChecks)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    raise SystemExit(0 if result.wasSuccessful() else 1)
