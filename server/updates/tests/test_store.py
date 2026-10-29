import base64
import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path

MODULE_PATH = Path(__file__).resolve().parents[1] / 'apk-updates.py'
spec = importlib.util.spec_from_file_location('apk_updates', MODULE_PATH)
apk_updates = importlib.util.module_from_spec(spec)
# Configure temporary storage before importing module-level constants? Module reads env at import.
_tmp = tempfile.mkdtemp()
os.environ['VPN_UPDATES_ROOT'] = _tmp
os.environ['VPN_UPDATES_MANIFEST'] = str(Path(_tmp) / 'manifest.json')
os.environ['VPN_UPDATES_APK_DIR'] = str(Path(_tmp) / 'apk')
os.environ['VPN_UPDATES_BASE_URL'] = 'https://example.test'
spec.loader.exec_module(apk_updates)


class StoreTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(os.environ['VPN_UPDATES_ROOT'])
        for p in (self.root / 'apk',):
            p.mkdir(parents=True, exist_ok=True)
        manifest = self.root / 'manifest.json'
        if manifest.exists():
            manifest.unlink()
        apk_updates.invalidate_manifest_cache()

    def test_empty_manifest(self):
        manifest = apk_updates.get_manifest()
        self.assertEqual(manifest['apps'], {})

    def test_publish_and_check(self):
        apk_bytes = b'fake apk content'
        entry, target = apk_updates.publish_app(
            app_id='com.example.test',
            apk_bytes=apk_bytes,
            version_code=5,
            version_name='1.2.3',
            min_supported_version_code=3,
            changelog='hello',
        )
        self.assertTrue(target.is_file())
        self.assertEqual(entry['sha256'], apk_updates.sha256_bytes(apk_bytes))
        manifest = apk_updates.get_manifest(force=True)
        response = apk_updates.check_response(manifest, 'com.example.test', 2)
        self.assertIsNotNone(response)
        self.assertTrue(response['update_available'])
        self.assertTrue(response['force_update'])  # 2 < 3
        self.assertEqual(response['latest_version_code'], 5)
        # Current equal to latest => not available.
        response2 = apk_updates.check_response(manifest, 'com.example.test', 5)
        self.assertFalse(response2['update_available'])
        self.assertFalse(response2['force_update'])

    def test_invalid_app_id(self):
        with self.assertRaises(ValueError):
            apk_updates.publish_app('bad app', b'x', version_code=1,
                                    version_name='1', min_supported_version_code=1)

    def test_http_publish_roundtrip(self):
        # publish_app is already covered; verify JSON manifest is readable
        apk_updates.publish_app('com.example.x', b'abc', version_code=1,
                                version_name='0.1', min_supported_version_code=1)
        raw = json.loads(Path(os.environ['VPN_UPDATES_MANIFEST']).read_text())
        self.assertIn('com.example.x', raw['apps'])


if __name__ == '__main__':
    unittest.main()
