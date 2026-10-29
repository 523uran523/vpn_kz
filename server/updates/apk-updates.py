#!/usr/bin/env python3
"""Self-hosted APK update service for all VPN/Flutter applications.

One small HTTP service (127.0.0.1:8100) sits behind Caddy and answers:

    GET /api/updates/check?app_id=<id>&version_code=<int>

for every application that shares this server.  It reads a single JSON manifest
(`/var/lib/vpn-updates/manifest.json`) and returns the contract described in
the project update specification.  APK files live in `/var/lib/vpn-updates/apk`
and are served from `/apk/<file>` with the correct MIME type.

Publishing is done either through the CLI form of this file:

    python3 /opt/vpn-updates/apk-updates.py --publish ...

or with an authenticated POST to /api/updates/publish.  No secrets are required
for the read path, so the read path can be cached aggressively.
"""

import argparse
import base64
import hashlib
import hmac
import ipaddress
import json
import os
import re
import secrets
import shutil
import sys
import tempfile
import threading
import time
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlparse

APP_ID_RE = re.compile(r'^[A-Za-z0-9][A-Za-z0-9._-]{0,199}$')
APK_NAME_RE = re.compile(r'^[A-Za-z0-9][A-Za-z0-9._+-]{0,199}\.apk$')
BODY_LIMIT = 256 * 1024 * 1024

ROOT = Path(os.environ.get('VPN_UPDATES_ROOT', '/var/lib/vpn-updates'))
MANIFEST_PATH = Path(os.environ.get(
    'VPN_UPDATES_MANIFEST', str(ROOT / 'manifest.json')))
APK_DIR = Path(os.environ.get(
    'VPN_UPDATES_APK_DIR', str(ROOT / 'apk')))
LISTEN_HOST = os.environ.get('VPN_UPDATES_HOST', '127.0.0.1')
LISTEN_PORT = int(os.environ.get('VPN_UPDATES_PORT', '8100'))
BASE_URL = os.environ.get(
    'VPN_UPDATES_BASE_URL',
    'https://kzvk.212-19-134-251.sslip.io:8443').rstrip('/')
ADMIN_SECRET = os.environ.get('VPN_UPDATES_ADMIN_SECRET', '')
RATE_WINDOW = 60
RATE_LIMIT = int(os.environ.get('VPN_UPDATES_RATE_LIMIT', '30'))
MANIFEST_CACHE_TTL = 5

_lock = threading.RLock()
_manifest_cache = None
_manifest_mtime = None
_manifest_cached_at = 0.0
_rate_buckets = {}


def log(message):
    sys.stdout.write(time.strftime('%Y-%m-%dT%H:%M:%S') + ' ' + message + '\n')
    sys.stdout.flush()


def utc_now():
    return datetime.now(timezone.utc).isoformat()


def empty_manifest():
    return {'updated_at': utc_now(), 'apps': {}}


def read_manifest_from_disk():
    if not MANIFEST_PATH.is_file():
        return empty_manifest()
    try:
        with MANIFEST_PATH.open('r', encoding='utf-8') as fh:
            data = json.load(fh)
    except (OSError, json.JSONDecodeError) as exc:
        log('manifest read failed: ' + repr(exc))
        return empty_manifest()
    if not isinstance(data, dict):
        return empty_manifest()
    if not isinstance(data.get('apps'), dict):
        data['apps'] = {}
    data.setdefault('updated_at', utc_now())
    return data


def manifest_mtime():
    try:
        return MANIFEST_PATH.stat().st_mtime
    except OSError:
        return None


def get_manifest(force=False):
    global _manifest_cache, _manifest_mtime, _manifest_cached_at
    now = time.monotonic()
    with _lock:
        mtime = manifest_mtime()
        stale = (
            force
            or _manifest_cache is None
            or mtime != _manifest_mtime
            or now - _manifest_cached_at > MANIFEST_CACHE_TTL
        )
        if stale:
            _manifest_cache = read_manifest_from_disk()
            _manifest_mtime = mtime
            _manifest_cached_at = now
        # Return a shallow copy so callers cannot mutate the cache.
        return {
            'updated_at': _manifest_cache.get('updated_at'),
            'apps': dict(_manifest_cache.get('apps', {})),
        }


def invalidate_manifest_cache():
    global _manifest_cache, _manifest_mtime, _manifest_cached_at
    with _lock:
        _manifest_cache = None
        _manifest_mtime = None
        _manifest_cached_at = 0.0


def atomic_write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, name = tempfile.mkstemp(prefix='.' + path.name + '-', dir=path.parent)
    try:
        os.fchmod(fd, 0o644 if path.suffix != '.json' else 0o644)
        with os.fdopen(fd, 'wb') as out:
            out.write(data)
            out.flush()
            os.fsync(out.fileno())
        os.replace(name, path)
    except Exception:
        try:
            os.unlink(name)
        except OSError:
            pass
        raise


def save_manifest(manifest):
    manifest['updated_at'] = utc_now()
    raw = json.dumps(manifest, ensure_ascii=False, indent=2).encode('utf-8') + b'\n'
    atomic_write(MANIFEST_PATH, raw)
    invalidate_manifest_cache()


def safe_app_id(value):
    return bool(value) and bool(APP_ID_RE.fullmatch(value))


def safe_apk_name(value):
    return bool(value) and bool(APK_NAME_RE.fullmatch(value))


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def copy_apk_to_store(apk_bytes, apk_name):
    if not safe_apk_name(apk_name):
        raise ValueError('unsafe_apk_name')
    APK_DIR.mkdir(parents=True, exist_ok=True)
    target = APK_DIR / apk_name
    # Temp file in the same directory keeps the rename atomic.
    fd, tmp_name = tempfile.mkstemp(prefix='.' + apk_name + '-', dir=APK_DIR)
    tmp_path = Path(tmp_name)
    try:
        with os.fdopen(fd, 'wb') as out:
            out.write(apk_bytes)
            out.flush()
            os.fsync(out.fileno())
        os.replace(tmp_path, target)
    except Exception:
        try:
            tmp_path.unlink()
        except OSError:
            pass
        raise
    return target


def build_entry(app_id, apk_name, version_code, version_name, min_supported,
                changelog, force_update=False):
    if not safe_app_id(app_id):
        raise ValueError('unsafe_app_id')
    if not safe_apk_name(apk_name):
        raise ValueError('unsafe_apk_name')
    version_code = int(version_code)
    min_supported = int(min_supported)
    if version_code < 0 or min_supported < 0:
        raise ValueError('negative_version_code')
    return {
        'app_id': app_id,
        'latest_version_code': version_code,
        'latest_version_name': str(version_name),
        'min_supported_version_code': min_supported,
        'apk_file': apk_name,
        'apk_url': BASE_URL + '/apk/' + apk_name,
        'sha256': None,  # filled by publish helpers
        'changelog': changelog or '',
        'force_update': bool(force_update),
    }


def publish_app(app_id, apk_bytes, *, version_code, version_name,
                min_supported_version_code=1, changelog='', apk_name=None,
                force_update=False):
    if not safe_app_id(app_id):
        raise ValueError('unsafe_app_id')
    if apk_name is None:
        slug = app_id.replace('.', '-')
        ver = str(version_name).replace('+', '-')
        apk_name = slug + '-v' + ver + '.apk'
    if not safe_apk_name(apk_name):
        raise ValueError('unsafe_apk_name')

    digest = sha256_bytes(apk_bytes)
    target = copy_apk_to_store(apk_bytes, apk_name)

    manifest = get_manifest(force=True)

    previous = manifest.get('apps', {}).get(app_id)
    if isinstance(previous, dict):
        previous_name = previous.get('apk_file')
        if isinstance(previous_name, str) and safe_apk_name(previous_name) and previous_name != apk_name:
            previous_target = (APK_DIR / previous_name).resolve()
            try:
                previous_target.relative_to(APK_DIR.resolve())
            except ValueError:
                pass
            else:
                try:
                    previous_target.unlink()
                except FileNotFoundError:
                    pass
                except OSError as exc:
                    log('could not remove previous apk ' + previous_name + ': ' + repr(exc))

    entry = build_entry(
        app_id=app_id,
        apk_name=apk_name,
        version_code=version_code,
        version_name=version_name,
        min_supported=min_supported_version_code,
        changelog=changelog,
        force_update=force_update,
    )
    entry['sha256'] = digest
    manifest.setdefault('apps', {})[app_id] = entry
    save_manifest(manifest)
    log('published ' + app_id + ' -> ' + apk_name + ' (' + digest + ')')
    return entry, target


def constant_time_equals(a, b):
    if not isinstance(a, str) or not isinstance(b, str):
        return False
    return hmac.compare_digest(a.encode('utf-8'), b.encode('utf-8'))


def allow_request(client_ip):
    now = time.monotonic()
    with _lock:
        bucket = _rate_buckets.setdefault(client_ip, [])
        # Drop timestamps outside the window.
        cutoff = now - RATE_WINDOW
        while bucket and bucket[0] < cutoff:
            bucket.pop(0)
        if len(bucket) >= RATE_LIMIT:
            return False
        bucket.append(now)
        return True


def check_response(manifest, app_id, current_code):
    apps = manifest.get('apps', {})
    app = apps.get(app_id)
    if not isinstance(app, dict):
        return None
    latest = int(app.get('latest_version_code', 0))
    min_supported = int(app.get('min_supported_version_code', 0))
    force = bool(app.get('force_update', False)) or current_code < min_supported
    return {
        'app_id': app_id,
        'latest_version_code': latest,
        'latest_version_name': str(app.get('latest_version_name', '')),
        'min_supported_version_code': min_supported,
        'apk_url': str(app.get('apk_url', '')),
        'sha256': str(app.get('sha256', '')),
        'changelog': str(app.get('changelog', '')),
        'force_update': force,
        'update_available': current_code < latest,
    }


class Handler(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    server_version = 'VPN-Updates/1.0'

    def log_message(self, fmt, *args):
        log(self.address_string() + ' ' + (fmt % args))

    def _client_ip(self):
        # Caddy sets X-Forwarded-For; fall back to direct peer.
        forwarded = self.headers.get('X-Forwarded-For', '').split(',')[0].strip()
        if forwarded:
            try:
                ipaddress.ip_address(forwarded)
                return forwarded
            except ValueError:
                pass
        return self.client_address[0]

    def _send_json(self, status, payload, cache_seconds=0):
        raw = json.dumps(payload, ensure_ascii=False).encode('utf-8')
        self.send_response(status)
        self.send_header('Content-Type', 'application/json; charset=utf-8')
        self.send_header('Content-Length', str(len(raw)))
        self.send_header('Cache-Control',
                         'public, max-age=' + str(cache_seconds) if cache_seconds
                         else 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.end_headers()
        self.wfile.write(raw)

    def _send_error(self, status, code, message):
        self._send_json(status, {'error': code, 'message': message})

    def do_GET(self):
        parsed = urlparse(self.path)
        path = parsed.path.rstrip('/') or '/'
        if not allow_request(self._client_ip()):
            self._send_error(429, 'rate_limited', 'Too many requests.')
            return

        if path == '/healthz':
            manifest = get_manifest()
            self._send_json(200, {
                'status': 'ok',
                'apps': len(manifest.get('apps', {})),
                'updated_at': manifest.get('updated_at'),
            }, cache_seconds=0)
            return

        if path == '/api/updates/check':
            params = parse_qs(parsed.query)
            app_id = (params.get('app_id') or [''])[0].strip()
            version_raw = (params.get('version_code') or [''])[0].strip()
            if not safe_app_id(app_id):
                self._send_error(400, 'invalid_app_id',
                                 'app_id must be a non-empty identifier.')
                return
            if not version_raw.isdigit():
                self._send_error(400, 'invalid_version_code',
                                 'version_code must be a non-negative integer.')
                return
            current_code = int(version_raw)
            manifest = get_manifest()
            response = check_response(manifest, app_id, current_code)
            if response is None:
                self._send_error(404, 'app_not_found',
                                 'No update metadata is published for this app_id.')
                return
            # Short CDN/browser cache; clients also cache locally.
            self._send_json(200, response, cache_seconds=60)
            return

        if path.startswith('/apk/'):
            name = path[len('/apk/'):]
            # Strip any accidental nested path, then validate.
            name = name.split('/')[-1]
            if not safe_apk_name(name):
                self._send_error(400, 'invalid_apk_name', 'Unsafe APK file name.')
                return
            target = (APK_DIR / name).resolve()
            try:
                target.relative_to(APK_DIR.resolve())
            except ValueError:
                self._send_error(400, 'invalid_apk_name', 'Unsafe APK file name.')
                return
            if not target.is_file():
                self._send_error(404, 'apk_not_found', 'APK file is not available.')
                return
            try:
                size = target.stat().st_size
                self.send_response(200)
                self.send_header('Content-Type',
                                 'application/vnd.android.package-archive')
                self.send_header('Content-Length', str(size))
                self.send_header('Content-Disposition',
                                 'attachment; filename="' + name + '"')
                self.send_header('Cache-Control', 'public, max-age=86400')
                self.send_header('X-Content-Type-Options', 'nosniff')
                self.end_headers()
                with target.open('rb') as fh:
                    shutil.copyfileobj(fh, self.wfile, length=64 * 1024)
            except (OSError, BrokenPipeError):
                pass
            return

        self._send_error(404, 'not_found', 'Unknown endpoint.')

    def do_POST(self):
        parsed = urlparse(self.path)
        path = parsed.path.rstrip('/') or '/'
        if not allow_request(self._client_ip()):
            self._send_error(429, 'rate_limited', 'Too many requests.')
            return

        if path != '/api/updates/publish':
            self._send_error(404, 'not_found', 'Unknown endpoint.')
            return

        if not ADMIN_SECRET:
            self._send_error(403, 'publish_disabled',
                             'Publishing is disabled (no admin secret configured).')
            return
        if not constant_time_equals(
                self.headers.get('X-Admin-Secret', ''), ADMIN_SECRET):
            self._send_error(403, 'forbidden', 'Invalid or missing admin secret.')
            return

        length_header = self.headers.get('Content-Length')
        if not length_header or not length_header.isdigit():
            self._send_error(411, 'length_required',
                             'Content-Length is required.')
            return
        size = int(length_header)
        if size <= 0 or size > BODY_LIMIT:
            self._send_error(413, 'payload_too_large',
                             'Request body is empty or too large.')
            return

        try:
            body = self.rfile.read(size)
            payload = json.loads(body.decode('utf-8'))
        except (UnicodeDecodeError, json.JSONDecodeError):
            self._send_error(400, 'invalid_json', 'Request body must be JSON.')
            return

        app_id = str(payload.get('app_id', '')).strip()
        version_code = payload.get('version_code')
        version_name = payload.get('latest_version_name')
        min_supported = payload.get('min_supported_version_code', 1)
        changelog = payload.get('changelog', '')
        force_update = bool(payload.get('force_update', False))
        apk_b64 = payload.get('apk_base64')
        apk_name = payload.get('apk_name')

        if not safe_app_id(app_id):
            self._send_error(400, 'invalid_app_id', 'Invalid app_id.')
            return
        if not isinstance(version_code, int) or isinstance(version_code, bool):
            self._send_error(400, 'invalid_version_code', 'version_code must be int.')
            return
        if not isinstance(apk_b64, str) or not apk_b64:
            self._send_error(400, 'missing_apk', 'apk_base64 is required.')
            return
        try:
            apk_bytes = base64.b64decode(apk_b64, validate=True)
        except Exception:
            self._send_error(400, 'invalid_base64', 'apk_base64 is not valid base64.')
            return
        if not apk_bytes:
            self._send_error(400, 'empty_apk', 'APK payload is empty.')
            return
        try:
            entry, target = publish_app(
                app_id=app_id,
                apk_bytes=apk_bytes,
                version_code=version_code,
                version_name=version_name if version_name is not None else str(version_code),
                min_supported_version_code=min_supported,
                changelog=str(changelog or ''),
                apk_name=apk_name,
                force_update=force_update,
            )
        except (ValueError, OSError) as exc:
            self._send_error(400, 'publish_failed', str(exc))
            return
        self._send_json(200, {
            'status': 'published',
            'app_id': app_id,
            'apk_file': target.name,
            'sha256': entry['sha256'],
            'latest_version_code': entry['latest_version_code'],
        })
        return

    def do_HEAD(self):
        # Minimal support for health/download probes.
        if self.path.rstrip('/') == '/healthz':
            self.send_response(200)
            self.send_header('Content-Type', 'application/json; charset=utf-8')
            self.end_headers()
            return
        self.send_response(405)
        self.end_headers()


def run_service():
    ROOT.mkdir(parents=True, exist_ok=True)
    APK_DIR.mkdir(parents=True, exist_ok=True)
    httpd = ThreadingHTTPServer((LISTEN_HOST, LISTEN_PORT), Handler)
    log('listening on ' + LISTEN_HOST + ':' + str(LISTEN_PORT))
    log('root=' + str(ROOT) + ' base_url=' + BASE_URL)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        httpd.server_close()


def run_publish(args):
    apk_path = Path(args.apk)
    if not apk_path.is_file():
        print('APK file not found: ' + str(apk_path), file=sys.stderr)
        return 2
    apk_bytes = apk_path.read_bytes()
    if not apk_bytes:
        print('APK file is empty.', file=sys.stderr)
        return 2
    try:
        entry, target = publish_app(
            app_id=args.app_id,
            apk_bytes=apk_bytes,
            version_code=args.version_code,
            version_name=args.version_name,
            min_supported_version_code=args.min_supported,
            changelog=args.changelog or '',
            apk_name=args.apk_name,
            force_update=args.force,
        )
    except (ValueError, OSError) as exc:
        print('Publish failed: ' + str(exc), file=sys.stderr)
        return 2
    print(json.dumps({'status': 'published', 'entry': entry,
                      'apk_path': str(target)}, ensure_ascii=False, indent=2))
    return 0


def main():
    parser = argparse.ArgumentParser(description='VPN/APK self-update service')
    parser.add_argument('--serve', action='store_true', help='Run HTTP service (default).')
    parser.add_argument('--publish', action='store_true',
                        help='Publish one APK from the CLI instead of serving.')
    parser.add_argument('--app-id', dest='app_id')
    parser.add_argument('--apk', dest='apk')
    parser.add_argument('--version-code', dest='version_code', type=int)
    parser.add_argument('--version-name', dest='version_name')
    parser.add_argument('--min-supported', dest='min_supported', type=int, default=1)
    parser.add_argument('--changelog', dest='changelog', default='')
    parser.add_argument('--apk-name', dest='apk_name')
    parser.add_argument('--force', dest='force', action='store_true')
    args = parser.parse_args()

    if args.publish:
        missing = [name for name in ('app_id', 'apk', 'version_name')
                   if getattr(args, name.replace('-', '_'), None) is None]
        # version_code is required too
        if args.version_code is None:
            missing.append('version_code')
        if missing:
            parser.error('missing required publish options: ' + ', '.join(missing))
        return run_publish(args)

    run_service()


if __name__ == '__main__':
    sys.exit(main())
