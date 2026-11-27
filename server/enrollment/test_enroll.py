#!/usr/bin/env python3
"""Offline checks for kzvk_enroll.

The service itself only runs as root on the server. This test replaces the
config paths, the sing-box binary and systemctl with local stand-ins so the
registration logic can be exercised on a workstation without touching any real
service.
"""

import base64
import json
import os
import secrets
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import kzvk_enroll as svc  # noqa: E402


KZ_TEMPLATE = {
    'log': {'level': 'warn'},
    'inbounds': [{
        'type': 'vless', 'tag': 'vless-in', 'listen': '0.0.0.0', 'listen_port': 443,
        'users': [{'uuid': '11111111-2222-3333-4444-555555555555', 'flow': 'xtls-rprx-vision'}],
        'tls': {'enabled': True, 'server_name': 'www.microsoft.com', 'reality': {
            'enabled': True, 'handshake': {'server': 'www.microsoft.com', 'server_port': 443},
            'private_key': 'g6ZN0ouIEJt6geB956aH8fpwpFRhwe3G3Te-VJMoASs',
            'short_id': ['0123456789abcdef']}},
    }],
    'outbounds': [{'type': 'direct', 'tag': 'direct'}],
    'route': {'final': 'direct'},
}

VK_TEMPLATE = {
    'log': {'disabled': True},
    'endpoints': [{
        'type': 'wireguard', 'tag': 'wg-vk', 'system': False, 'mtu': 1420,
        'address': ['10.77.77.1/32'], 'listen_port': 51888,
        'private_key': 'SNMucOTxCKuhY89xvZ2xq6pKQivEhmPVojgAwn3cSUA=', 'workers': 2,
        'peers': [
            {'public_key': base64.b64encode(bytes(range(32))).decode(), 'allowed_ips': ['10.77.77.2/32']},
            {'public_key': base64.b64encode(bytes(range(1, 33))).decode(), 'allowed_ips': ['10.77.77.3/32']},
        ],
    }],
    'outbounds': [{'type': 'direct', 'tag': 'internet'}],
    'route': {'final': 'internet'},
}


class EnrollmentTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        self.kz_path = root / 'kz.json'
        self.vk_path = root / 'vk.json'
        self.state_dir = root / 'state'
        self.state_file = self.state_dir / 'state.json'
        self.secret_file = root / 'admin.secret'
        self.backups = root / 'backups'
        self.backups.mkdir()
        self.kz_path.write_bytes((json.dumps(KZ_TEMPLATE, indent=2) + '\n').encode())
        self.vk_path.write_bytes((json.dumps(VK_TEMPLATE, indent=2) + '\n').encode())
        os.chmod(self.kz_path, 0o600)
        os.chmod(self.vk_path, 0o600)
        self.secret_file.write_text('test-secret\n')

        self.restarts = []
        self.checked = []

        def fake_run(*args, timeout=30):
            if args[0] == 'systemctl':
                if args[1] == 'restart':
                    self.restarts.append(args[2])
                return mock.Mock(returncode=0, stdout='', stderr='')
            if Path(args[0]).name == 'sing-box':
                self.checked.append(args[3])
                return mock.Mock(returncode=0, stdout='', stderr='')
            return mock.Mock(returncode=0, stdout='', stderr='')

        self.patches = [
            mock.patch.object(svc, 'KZ_CONFIG', self.kz_path),
            mock.patch.object(svc, 'VK_CONFIG', self.vk_path),
            mock.patch.object(svc, 'STATE_DIR', self.state_dir),
            mock.patch.object(svc, 'STATE_FILE', self.state_file),
            mock.patch.object(svc, 'SECRET_FILE', self.secret_file),
            mock.patch.object(svc, 'BACKUP_ROOT', self.backups),
            mock.patch.object(svc, 'run', fake_run),
            mock.patch.object(svc, 'unit_state', lambda unit: {'active': True, 'pid': 42}),
            mock.patch.object(svc, 'require_root_file', lambda path: None),
            mock.patch.dict(svc.PUBLIC_CACHE, {}, clear=True),
        ]
        for patch in self.patches:
            patch.start()

    def tearDown(self):
        for patch in reversed(self.patches):
            patch.stop()
        self.tmp.cleanup()

    def device_key(self):
        return base64.b64encode(secrets.token_bytes(32)).decode()

    def issue(self):
        return svc.issue_key('test-secret')

    def test_key_format_and_single_use(self):
        code = self.issue()
        self.assertRegex(code, r'^KZVK-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$')
        result = svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'TECNO AE11')
        self.assertTrue(result['ok'])
        with self.assertRaises(PermissionError):
            svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'TECNO AE11')

    def test_bad_secret_and_unknown_key(self):
        with self.assertRaises(PermissionError):
            svc.issue_key('wrong')
        with self.assertRaises(PermissionError):
            svc.activate('KZVK-AAAA-BBBB-CCCC', 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'x')

    def test_existing_users_and_peers_survive(self):
        code = self.issue()
        result = svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'TECNO')
        kz = json.loads(self.kz_path.read_text())
        vk = json.loads(self.vk_path.read_text())
        users = [u['uuid'] for u in kz['inbounds'][0]['users']]
        self.assertIn('11111111-2222-3333-4444-555555555555', users)
        self.assertIn(result['kz_uuid'], users)
        self.assertEqual(len(users), 2)
        peers = [p['allowed_ips'][0] for p in vk['endpoints'][0]['peers']]
        self.assertIn('10.77.77.2/32', peers)
        self.assertIn('10.77.77.3/32', peers)
        self.assertIn(result['address'], peers)
        self.assertEqual(len(peers), 3)

    def test_second_device_gets_next_free_address(self):
        first = svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'a')
        second = svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'b')
        self.assertEqual(first['address'], '10.77.77.4/32')
        self.assertEqual(second['address'], '10.77.77.5/32')

    def test_same_device_reuses_identity(self):
        key = self.device_key()
        first = svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', key, 'a')
        second = svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', key, 'a')
        self.assertEqual(first['address'], second['address'])
        self.assertEqual(first['kz_uuid'], second['kz_uuid'])
        self.assertFalse(second['kz_changed'])
        self.assertFalse(second['vk_changed'])

    def test_retry_after_lost_answer_reissues_same_profiles(self):
        key = self.device_key()
        code = self.issue()
        first = svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', key, 'a')
        # Same key + same device → reissued profiles without touching state.
        again = svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', key, 'a')
        self.assertTrue(again['recovered'])
        self.assertEqual(first['address'], again['address'])
        self.assertEqual(first['kz_uuid'], again['kz_uuid'])
        self.assertEqual(first['kz_profile'], again['kz_profile'])
        self.assertEqual(first['vk_profile'], again['vk_profile'])
        self.assertFalse(again['kz_changed'])
        self.assertFalse(again['vk_changed'])
        # A different device must never receive someone else's profiles.
        with self.assertRaises(PermissionError):
            svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'b')

    def test_profiles_match_client_schema(self):
        result = svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'a')
        kz = result['kz_profile']
        self.assertEqual(kz['inbounds'][0]['mtu'], 1400)
        self.assertEqual(kz['inbounds'][0]['dns_mode'], 'hijack')
        self.assertEqual(kz['outbounds'][0]['uuid'], result['kz_uuid'])
        self.assertEqual(kz['outbounds'][0]['tls']['reality']['short_id'], '0123456789abcdef')
        self.assertEqual(kz['route']['final'], 'proxy')
        vk = result['vk_profile']
        self.assertEqual(set(vk), {'version', 'server', 'vk_call_url', 'peer_public_key', 'address', 'dns', 'mtu'})
        self.assertEqual(vk['server'], '212.19.134.251:56001')
        self.assertEqual(vk['mtu'], 1280)
        self.assertEqual(vk['address'], result['address'])
        self.assertEqual(len(vk['peer_public_key']), 44)

    def test_public_keys_derived_from_configs(self):
        self.assertEqual(len(svc.kz_public_key()), 43)
        self.assertEqual(svc.kz_public_key(), 'zkU9lWIz-XarSWRtt_aIH_Tj191oKUty31IMnkg3JxY')
        self.assertEqual(len(svc.vk_public_key()), 44)

    def test_rejects_bad_call_url_and_device_key(self):
        code = self.issue()
        with self.assertRaises(ValueError):
            svc.activate(code, 'https://vk.com.evil.invalid/call/join/AbCdEf123456', self.device_key(), 'a')
        with self.assertRaises(ValueError):
            svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', 'not-base64', 'a')

    def test_accepts_vk_com_and_normalizes_to_vk_ru(self):
        # Владелец копирует ссылку из приложения VK; домен бывает vk.com и vk.me.
        for link in ('https://vk.com/call/join/AbCdEf123456',
                     'https://m.vk.com/call/join/AbCdEf123456',
                     'https://vk.me/call/join/AbCdEf123456'):
            result = svc.activate(self.issue(), link, self.device_key(), 'a')
            self.assertEqual(result['vk_profile']['vk_call_url'], 'https://vk.ru/call/join/AbCdEf123456')

    def test_restart_only_affected_units(self):
        self.restarts.clear()
        svc.activate(self.issue(), 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'a')
        self.assertEqual(self.restarts, ['sing-box.service', 'kz-vk-backend.service'])

    def test_rollback_when_candidate_check_fails(self):
        original = self.kz_path.read_bytes()
        code = self.issue()

        def failing_run(*args, timeout=30):
            if Path(args[0]).name == 'sing-box':
                return mock.Mock(returncode=1, stdout='', stderr='bad')
            return mock.Mock(returncode=0, stdout='', stderr='')

        with mock.patch.object(svc, 'run', failing_run):
            with self.assertRaises(RuntimeError):
                svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'a')
        self.assertEqual(self.kz_path.read_bytes(), original)
        state = json.loads(self.state_file.read_text())
        self.assertFalse(any(v.get('used') for v in state['keys'].values()))

    def test_bad_secret_is_throttled(self):
        with mock.patch.dict(svc.FAILS, {}, clear=True):
            for _ in range(svc.FAIL_LIMIT):
                with self.assertRaises(PermissionError):
                    svc.issue_key('wrong', '10.0.0.9')
            with self.assertRaises(PermissionError) as ctx:
                svc.issue_key('test-secret', '10.0.0.9')
            self.assertEqual(str(ctx.exception), 'too_many_attempts')
            svc.issue_key('test-secret', '10.0.0.10')

    def test_expired_key_rejected(self):
        code = self.issue()
        state = json.loads(self.state_file.read_text())
        for record in state['keys'].values():
            record['expires'] = 1
        self.state_file.write_text(json.dumps(state))
        with self.assertRaises(PermissionError):
            svc.activate(code, 'https://vk.ru/call/join/AbCdEf123456', self.device_key(), 'a')

    def test_bench_status_shape(self):
        status = svc.bench_status()
        self.assertEqual(status['server'], '212.19.134.251')
        self.assertEqual(status['kz']['users'], 1)
        self.assertEqual(status['vk']['peers'], 2)
        self.assertEqual(status['vk']['port'], 56001)


if __name__ == '__main__':
    unittest.main(verbosity=2)
