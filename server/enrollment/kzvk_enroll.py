#!/usr/bin/env python3
"""KZ/VK enrollment service.

Local HTTP service (127.0.0.1:8099) behind Caddy. Issues one-time activation
keys, registers an Android device into the ordinary KZ sing-box inbound and the
VK WireGuard backend, and returns both ready-to-import profiles.

Runs as root: it rewrites /etc/sing-box/config.json and
/etc/kz-vk-tunnel/backend.json, validates them with `sing-box check` and
restarts only the affected units. Existing users/peers are never removed.
"""

import base64
import copy
import hashlib
import hmac
import ipaddress
import json
import os
import re
import secrets
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time
import traceback
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlparse

P25519 = 2 ** 255 - 19
A24 = 121665

SERVICE_NAME = 'kzvk-enroll'
LISTEN = ('127.0.0.1', 8099)

STATE_DIR = Path('/var/lib/kzvk-enroll')
STATE_FILE = STATE_DIR / 'state.json'
SECRET_FILE = Path('/etc/kzvk-enroll/admin.secret')
LOCK_FILE = Path('/run/lock/kzvk-enroll.lock')

KZ_CONFIG = Path('/etc/sing-box/config.json')
VK_CONFIG = Path('/etc/kz-vk-tunnel/backend.json')
KZ_SERVICE = 'sing-box.service'
VK_BACKEND = 'kz-vk-backend.service'
VK_RELAY = 'kz-vk-relay.service'
ENGINE = '/usr/bin/sing-box'
BACKUP_ROOT = Path('/var/backups')

SERVER_HOST = '212.19.134.251'
VK_PORT = 56001
KZ_TUN_ADDRESS = ['172.19.0.1/30', 'fdfe:dcba:9876::1/126']
KZ_TUN_DNS = ['172.19.0.2', 'fdfe:dcba:9876::2']
VK_POOL = ipaddress.ip_network('10.77.77.0/24')
VK_FIRST, VK_LAST = 4, 254
MAX_DEVICES = 24
MAX_ACTIVE_KEYS = 10
KEY_TTL = 24 * 3600
BENCH_MAX = 8 * 1024 * 1024
BODY_MAX = 16 * 1024
CALL_URL = re.compile(r'^https://vk\.ru/call/join/[A-Za-z0-9_-]{10,256}$')

LOCK = threading.Lock()
PUBLIC_CACHE = {}
FAILS = {}
FAIL_WINDOW = 300
FAIL_LIMIT = 8


def log(message):
    sys.stdout.write(time.strftime('%Y-%m-%dT%H:%M:%S') + ' ' + message + '\n')
    sys.stdout.flush()


def run(*args, timeout=30):
    return subprocess.run(args, capture_output=True, text=True, timeout=timeout,
                          env={'PATH': '/usr/sbin:/usr/bin:/sbin:/bin', 'LC_ALL': 'C'})


def unit_state(unit):
    p = run('systemctl', 'show', unit, '-p', 'ActiveState', '-p', 'MainPID')
    if p.returncode != 0:
        return {'active': False, 'pid': 0}
    values = dict(line.split('=', 1) for line in p.stdout.splitlines() if '=' in line)
    return {'active': values.get('ActiveState') == 'active', 'pid': int(values.get('MainPID') or 0)}


def require_root_file(path):
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_mode & 0o022:
        raise RuntimeError('unsafe_root_file')
    for parent in path.parents:
        st = parent.lstat()
        if not stat.S_ISDIR(st.st_mode) or st.st_uid != 0 or st.st_mode & 0o022:
            raise RuntimeError('unsafe_root_directory')


def atomic_write(path, data, mode=0o600):
    fd, name = tempfile.mkstemp(prefix='.' + path.name + '-', dir=path.parent)
    try:
        os.fchmod(fd, mode)
        with os.fdopen(fd, 'wb') as out:
            out.write(data)
            out.flush()
            os.fsync(out.fileno())
        os.replace(name, path)
        flags = os.O_RDONLY | getattr(os, 'O_DIRECTORY', 0)
        try:
            dirfd = os.open(path.parent, flags)
        except OSError:
            return
        try:
            os.fsync(dirfd)
        finally:
            os.close(dirfd)
    except Exception:
        try:
            os.unlink(name)
        except OSError:
            pass
        raise


def engine_check(path):
    p = run(ENGINE, 'check', '-c', str(path), timeout=30)
    if p.returncode != 0:
        raise RuntimeError('candidate_check_failed')
    return True


def backup(pairs, tag):
    folder = BACKUP_ROOT / (tag + '-' + time.strftime('%Y%m%d-%H%M%S') + '-' + secrets.token_hex(3))
    folder.mkdir(mode=0o700)
    saved = {}
    for name, data in pairs.items():
        target = folder / name
        fd = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, 'O_NOFOLLOW', 0), 0o600)
        with os.fdopen(fd, 'wb') as out:
            out.write(data)
        saved[name] = target
    return folder, saved


def x25519_scalarmult(scalar, u):
    """RFC 7748 X25519 with the base point (u=9); no external dependencies."""
    k = bytearray(scalar)
    k[0] &= 248
    k[31] &= 127
    k[31] |= 64
    value = int.from_bytes(k, 'little')
    x1 = u
    x2, z2, x3, z3 = 1, 0, u, 1
    swap = 0
    for bit in range(254, -1, -1):
        swap ^= (value >> bit) & 1
        if swap:
            x2, x3 = x3, x2
            z2, z3 = z3, z2
        swap = (value >> bit) & 1
        a = (x2 + z2) % P25519
        aa = a * a % P25519
        b = (x2 - z2) % P25519
        bb = b * b % P25519
        e = (aa - bb) % P25519
        c = (x3 + z3) % P25519
        d = (x3 - z3) % P25519
        da = d * a % P25519
        cb = c * b % P25519
        x3 = pow((da + cb) % P25519, 2, P25519)
        z3 = x1 * pow((da - cb) % P25519, 2, P25519) % P25519
        x2 = aa * bb % P25519
        z2 = e * ((aa + A24 * e) % P25519) % P25519
    if swap:
        x2, x3 = x3, x2
        z2, z3 = z3, z2
    return x2 * pow(z2, P25519 - 2, P25519) % P25519


def decode_key(value):
    """sing-box writes Reality keys URL-safe and WireGuard keys standard base64."""
    text = (value or '').strip()
    if not text:
        raise RuntimeError('invalid_private_key')
    padded = text + '=' * (-len(text) % 4)
    for decoder in (base64.b64decode, base64.urlsafe_b64decode):
        try:
            raw = decoder(padded)
        except Exception:
            continue
        if len(raw) == 32:
            return raw
    raise RuntimeError('invalid_private_key')


def derive_public_raw(private_b64):
    return x25519_scalarmult(decode_key(private_b64), 9).to_bytes(32, 'little')


def derive_public(private_b64):
    """WireGuard style key: standard base64 with padding."""
    return base64.b64encode(derive_public_raw(private_b64)).decode()


def derive_public_url(private_b64):
    """Reality style key: URL-safe base64 without padding."""
    return base64.urlsafe_b64encode(derive_public_raw(private_b64)).decode().rstrip('=')


def kz_public_key():
    """Reality public key derived from the running inbound private key."""
    if 'kz' in PUBLIC_CACHE:
        return PUBLIC_CACHE['kz']
    config = json.loads(KZ_CONFIG.read_bytes())
    for inbound in config.get('inbounds', []):
        reality = (inbound.get('tls') or {}).get('reality') or {}
        if reality.get('enabled') and reality.get('private_key'):
            value = derive_public_url(reality['private_key'])
            PUBLIC_CACHE['kz'] = value
            return value
    raise RuntimeError('reality_inbound_not_found')


def vk_public_key():
    if 'vk' in PUBLIC_CACHE:
        return PUBLIC_CACHE['vk']
    config = json.loads(VK_CONFIG.read_bytes())
    for endpoint in config.get('endpoints', []):
        if endpoint.get('type') == 'wireguard' and endpoint.get('private_key'):
            value = derive_public(endpoint['private_key'])
            PUBLIC_CACHE['vk'] = value
            return value
    raise RuntimeError('vk_endpoint_not_found')


def load_state():
    if not STATE_FILE.is_file():
        return {'version': 1, 'keys': {}, 'devices': {}, 'pending': {}}
    data = json.loads(STATE_FILE.read_bytes())
    data.setdefault('version', 1)
    data.setdefault('keys', {})
    data.setdefault('devices', {})
    data.setdefault('pending', {})
    return data


def save_state(state):
    STATE_DIR.mkdir(mode=0o700, exist_ok=True)
    atomic_write(STATE_FILE, (json.dumps(state, indent=1, sort_keys=True) + '\n').encode())


def read_secret():
    if not SECRET_FILE.is_file():
        return ''
    return SECRET_FILE.read_text(encoding='utf-8').strip()


def key_hash(code):
    return hashlib.sha256(code.strip().upper().encode()).hexdigest()


def new_key():
    alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'
    parts = [''.join(secrets.choice(alphabet) for _ in range(4)) for _ in range(3)]
    return 'KZVK-' + '-'.join(parts)


def active_keys(state):
    now = time.time()
    return [k for k, v in state['keys'].items() if not v.get('used') and v.get('expires', 0) > now]


def throttle(address):
    """Slow down guessing of the owner's access code from the public page."""
    now = time.time()
    with LOCK:
        recent = [t for t in FAILS.get(address, []) if now - t < FAIL_WINDOW]
        FAILS[address] = recent
        return len(recent) >= FAIL_LIMIT


def note_failure(address):
    with LOCK:
        FAILS.setdefault(address, []).append(time.time())


def issue_key(secret, address=''):
    if address and throttle(address):
        raise PermissionError('too_many_attempts')
    expected = read_secret()
    if not expected or not hmac.compare_digest(secret.strip(), expected):
        note_failure(address)
        raise PermissionError('bad_secret')
    with LOCK:
        state = load_state()
        if len(active_keys(state)) >= MAX_ACTIVE_KEYS:
            raise RuntimeError('too_many_active_keys')
        code = new_key()
        state['keys'][key_hash(code)] = {'created': int(time.time()), 'expires': int(time.time()) + KEY_TTL, 'used': None, 'device': None}
        save_state(state)
    log('issued activation key')
    return code


def validate_call_url(value):
    # Владелец копирует ссылку из приложения VK, где домен бывает vk.com или
    # vk.me; транспорт всё равно пересобирает её на vk.ru, хэш звонка общий.
    value = (value or '').strip()
    value = re.sub(r'^https://(?:www\.)?(?:vk\.com|vk\.me|m\.vk\.com)/call/join/', 'https://vk.ru/call/join/', value)
    if not CALL_URL.match(value):
        raise ValueError('invalid_call_url')
    return value


def validate_device_key(value):
    value = (value or '').strip()
    try:
        raw = base64.b64decode(value, validate=True)
    except Exception:
        raise ValueError('invalid_device_key')
    if len(raw) != 32 or raw == bytes(32):
        raise ValueError('invalid_device_key')
    return base64.b64encode(raw).decode()


def occupied_addresses(vk_config, state):
    used = set()
    for endpoint in vk_config.get('endpoints', []):
        for peer in endpoint.get('peers', []):
            for prefix in peer.get('allowed_ips', []):
                try:
                    used.add(ipaddress.ip_network(prefix, strict=False).network_address)
                except ValueError:
                    continue
    for device in state['devices'].values():
        try:
            used.add(ipaddress.ip_network(device.get('address', ''), strict=False).network_address)
        except ValueError:
            continue
    return used


def allocate_address(vk_config, state):
    used = occupied_addresses(vk_config, state)
    for last in range(VK_FIRST, VK_LAST + 1):
        candidate = ipaddress.ip_address(int(VK_POOL.network_address) + last)
        if candidate not in used:
            return str(candidate) + '/32'
    raise RuntimeError('address_pool_exhausted')


def kz_profile(uuid_value):
    return {
        'log': {'level': 'warn', 'timestamp': False},
        'dns': {
            'servers': [{
                'type': 'https', 'tag': 'remote-dns', 'server': '1.1.1.1', 'server_port': 443,
                'path': '/dns-query', 'tls': {'enabled': True, 'server_name': 'cloudflare-dns.com'},
                'detour': 'proxy',
            }],
            'final': 'remote-dns', 'strategy': 'ipv4_only',
        },
        'inbounds': [{
            'type': 'tun', 'tag': 'tun-in', 'address': list(KZ_TUN_ADDRESS), 'mtu': 1400,
            'dns_mode': 'hijack', 'dns_address': list(KZ_TUN_DNS),
        }],
        'outbounds': [
            {
                'type': 'vless', 'tag': 'proxy', 'server': SERVER_HOST, 'server_port': 443,
                'uuid': uuid_value, 'flow': 'xtls-rprx-vision',
                'tls': {
                    'enabled': True, 'server_name': 'www.microsoft.com',
                    'utls': {'enabled': True, 'fingerprint': 'chrome'},
                    'reality': {'enabled': True, 'public_key': kz_public_key(), 'short_id': kz_short_id()},
                },
            },
            {'type': 'direct', 'tag': 'direct'},
        ],
        'route': {
            'rules': [
                {'action': 'sniff'},
                {'protocol': 'dns', 'action': 'hijack-dns'},
                {'ip_cidr': [SERVER_HOST + '/32'], 'action': 'route', 'outbound': 'direct'},
                {'ip_is_private': True, 'action': 'route', 'outbound': 'direct'},
            ],
            'final': 'proxy',
        },
    }


def kz_short_id():
    if 'sid' in PUBLIC_CACHE:
        return PUBLIC_CACHE['sid']
    config = json.loads(KZ_CONFIG.read_bytes())
    for inbound in config.get('inbounds', []):
        reality = (inbound.get('tls') or {}).get('reality') or {}
        short = reality.get('short_id')
        if isinstance(short, list) and short:
            PUBLIC_CACHE['sid'] = short[0]
            return short[0]
        if isinstance(short, str) and short:
            PUBLIC_CACHE['sid'] = short
            return short
    raise RuntimeError('reality_short_id_not_found')


def vk_profile(call_url, address):
    return {
        'version': 1, 'server': SERVER_HOST + ':' + str(VK_PORT), 'vk_call_url': call_url,
        'peer_public_key': vk_public_key(), 'address': address,
        'dns': ['1.1.1.1', '1.0.0.1'], 'mtu': 1280,
    }


def apply_kz(uuid_value):
    require_root_file(KZ_CONFIG)
    old = KZ_CONFIG.read_bytes()
    config = json.loads(old)
    inbounds = [i for i in config.get('inbounds', []) if i.get('type') == 'vless']
    if len(inbounds) != 1:
        raise RuntimeError('unexpected_kz_inbound')
    users = inbounds[0].setdefault('users', [])
    if not isinstance(users, list) or not users:
        raise RuntimeError('unexpected_kz_users')
    if any(u.get('uuid') == uuid_value for u in users):
        return {'changed': False, 'users': len(users)}
    before = [u.get('uuid') for u in users]
    candidate = copy.deepcopy(config)
    [i for i in candidate['inbounds'] if i.get('type') == 'vless'][0]['users'].append(
        {'uuid': uuid_value, 'flow': 'xtls-rprx-vision'})
    new = (json.dumps(candidate, indent=2) + '\n').encode()
    fd, probe = tempfile.mkstemp(prefix='.kz-check-', dir=KZ_CONFIG.parent)
    try:
        os.fchmod(fd, 0o600)
        with os.fdopen(fd, 'wb') as out:
            out.write(new)
        engine_check(probe)
    finally:
        os.unlink(probe)
    folder, _ = backup({'sing-box-config.json': old}, 'kzvk-enroll-kz')
    try:
        atomic_write(KZ_CONFIG, new, 0o600)
        p = run('systemctl', 'restart', KZ_SERVICE, timeout=60)
        if p.returncode != 0:
            raise RuntimeError('kz_restart_failed')
        deadline = time.time() + 20
        while time.time() < deadline and not unit_state(KZ_SERVICE)['active']:
            time.sleep(0.5)
        if not unit_state(KZ_SERVICE)['active']:
            raise RuntimeError('kz_not_active')
        applied = json.loads(KZ_CONFIG.read_bytes())
        current = [u.get('uuid') for u in [i for i in applied['inbounds'] if i.get('type') == 'vless'][0]['users']]
        if any(value not in current for value in before) or uuid_value not in current:
            raise RuntimeError('kz_users_lost')
    except Exception:
        atomic_write(KZ_CONFIG, old, 0o600)
        run('systemctl', 'restart', KZ_SERVICE, timeout=60)
        raise
    return {'changed': True, 'users': len(current), 'backup': str(folder)}


def apply_vk(public_key, address):
    require_root_file(VK_CONFIG)
    old = VK_CONFIG.read_bytes()
    config = json.loads(old)
    endpoints = [e for e in config.get('endpoints', []) if e.get('type') == 'wireguard']
    if len(endpoints) != 1:
        raise RuntimeError('unexpected_vk_endpoint')
    peers = endpoints[0].get('peers', [])
    if not isinstance(peers, list) or not peers:
        raise RuntimeError('unexpected_vk_peers')
    for peer in peers:
        if peer.get('public_key') == public_key:
            return {'changed': False, 'peers': len(peers), 'address': (peer.get('allowed_ips') or [address])[0]}
    target = ipaddress.ip_network(address)
    for peer in peers:
        for prefix in peer.get('allowed_ips', []):
            try:
                if ipaddress.ip_network(prefix, strict=False).overlaps(target):
                    raise RuntimeError('address_conflict')
            except ValueError:
                continue
    before = [p.get('public_key') for p in peers]
    candidate = copy.deepcopy(config)
    [e for e in candidate['endpoints'] if e.get('type') == 'wireguard'][0]['peers'].append(
        {'public_key': public_key, 'allowed_ips': [address]})
    new = (json.dumps(candidate, indent=2) + '\n').encode()
    fd, probe = tempfile.mkstemp(prefix='.vk-check-', dir=VK_CONFIG.parent)
    try:
        os.fchmod(fd, 0o600)
        with os.fdopen(fd, 'wb') as out:
            out.write(new)
        engine_check(probe)
    finally:
        os.unlink(probe)
    relay_was_active = unit_state(VK_RELAY)['active']
    folder, _ = backup({'backend.json': old}, 'kzvk-enroll-vk')
    try:
        atomic_write(VK_CONFIG, new, 0o600)
        if run('systemctl', 'restart', VK_BACKEND, timeout=60).returncode != 0:
            raise RuntimeError('vk_backend_restart_failed')
        if not unit_state(VK_BACKEND)['active']:
            raise RuntimeError('vk_backend_not_active')
        if relay_was_active and not unit_state(VK_RELAY)['active']:
            if run('systemctl', 'start', VK_RELAY, timeout=30).returncode != 0:
                raise RuntimeError('vk_relay_start_failed')
        if relay_was_active and not unit_state(VK_RELAY)['active']:
            raise RuntimeError('vk_relay_not_active')
        applied = json.loads(VK_CONFIG.read_bytes())
        current = [p.get('public_key') for p in [e for e in applied['endpoints'] if e.get('type') == 'wireguard'][0]['peers']]
        if any(value not in current for value in before) or public_key not in current:
            raise RuntimeError('vk_peers_lost')
    except Exception:
        atomic_write(VK_CONFIG, old, 0o600)
        run('systemctl', 'restart', VK_BACKEND, timeout=60)
        if relay_was_active:
            run('systemctl', 'start', VK_RELAY, timeout=30)
        raise
    return {'changed': True, 'peers': len(current), 'address': address, 'backup': str(folder)}


def activate(code, call_url, device_key, device_name):
    call_url = validate_call_url(call_url)
    device_key = validate_device_key(device_key)
    device_id = hashlib.sha256(base64.b64decode(device_key)).hexdigest()[:32]
    name = re.sub(r'[^\w .:+-]', '', (device_name or 'android'))[:48] or 'android'
    with LOCK:
        state = load_state()
        record = state['keys'].get(key_hash(code))
        now = int(time.time())
        if not record:
            raise PermissionError('unknown_key')
        if record.get('used'):
            # A lost answer must not cost a key. The same key presented by the
            # same device means the client never received the profiles (the
            # connection dropped while the units restarted): return them again
            # without allocating, restarting or changing anything. Any other
            # device presenting a spent key is still rejected.
            known = state['devices'].get(device_id)
            if known and record.get('device') == device_id and known.get('kz_uuid'):
                log('reissued profiles for device ' + device_id[:8])
                return {
                    'ok': True, 'address': known['address'], 'kz_uuid': known['kz_uuid'],
                    'kz_profile': kz_profile(known['kz_uuid']),
                    'vk_profile': vk_profile(call_url, known['address']),
                    'kz_changed': False, 'vk_changed': False, 'recovered': True,
                }
            raise PermissionError('key_already_used')
        if record.get('expires', 0) < now:
            raise PermissionError('key_expired')
        known = state['devices'].get(device_id)
        if known is None and len(state['devices']) >= MAX_DEVICES:
            raise RuntimeError('too_many_devices')
        vk_config = json.loads(VK_CONFIG.read_bytes())
        pending = state.setdefault('pending', {}).get(device_id)
        if known:
            address = known['address']
            kz_uuid = known.get('kz_uuid') or str(uuid.uuid4())
        elif pending and pending.get('key') == key_hash(code):
            # Retry after a partially applied enrollment: reuse the allocated
            # address and UUID so the ordinary inbound does not collect orphans.
            address, kz_uuid = pending['address'], pending['kz_uuid']
        else:
            address = allocate_address(vk_config, state)
            kz_uuid = str(uuid.uuid4())
        state['pending'][device_id] = {'address': address, 'kz_uuid': kz_uuid, 'key': key_hash(code)}
        save_state(state)
        kz_result = apply_kz(kz_uuid)
        try:
            vk_result = apply_vk(device_key, address)
        except Exception:
            if kz_result.get('changed'):
                log('vk apply failed, ordinary user kept for retry')
            raise
        state['pending'].pop(device_id, None)
        state['keys'][key_hash(code)]['used'] = now
        state['keys'][key_hash(code)]['device'] = device_id
        state['devices'][device_id] = {
            'address': address, 'created': known['created'] if known else now,
            'kz_uuid': kz_uuid, 'peer_public_key': device_key, 'name': name,
        }
        save_state(state)
    log('registered device ' + device_id[:8] + ' address ' + address)
    return {
        'ok': True, 'address': address, 'kz_uuid': kz_uuid,
        'kz_profile': kz_profile(kz_uuid),
        'vk_profile': vk_profile(call_url, address),
        'kz_users': kz_result.get('users'), 'vk_peers': vk_result.get('peers'),
        'kz_changed': kz_result.get('changed'), 'vk_changed': vk_result.get('changed'),
    }


def bench_status():
    peers = 0
    try:
        config = json.loads(VK_CONFIG.read_bytes())
        for endpoint in config.get('endpoints', []):
            peers += len(endpoint.get('peers', []))
    except Exception:
        peers = -1
    users = 0
    try:
        config = json.loads(KZ_CONFIG.read_bytes())
        for inbound in config.get('inbounds', []):
            users += len(inbound.get('users', []) or [])
    except Exception:
        users = -1
    return {
        'server': SERVER_HOST, 'time': int(time.time()),
        'kz': dict(unit_state(KZ_SERVICE), users=users, port=443),
        'vk': {'backend': unit_state(VK_BACKEND), 'relay': unit_state(VK_RELAY), 'peers': peers, 'port': VK_PORT},
    }


PAGE = """<!doctype html>
<html lang="ru"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>KZ/VK · регистрация</title>
<style>
:root{color-scheme:dark}
*{box-sizing:border-box}
body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;
background:radial-gradient(circle at 20% 0%,#17263d,#0a1220 60%);font-family:-apple-system,Segoe UI,Roboto,sans-serif;color:#e7eef8;padding:24px}
.card{width:100%;max-width:420px;background:linear-gradient(180deg,#17263d,#0d182a);border:1px solid #2a3d58;
border-radius:22px;padding:24px}
h1{margin:0 0 4px;font-size:20px;font-weight:600}
p.sub{margin:0 0 20px;color:#7c93b1;font-size:13px;line-height:1.45}
label{display:block;font-size:12px;letter-spacing:.08em;color:#7c93b1;margin:14px 0 6px;text-transform:uppercase}
input{width:100%;padding:13px 14px;border-radius:12px;border:1px solid #2a3d58;background:#0f1b2e;color:#e7eef8;font-size:15px}
input:focus{outline:none;border-color:#4c8dff}
button{width:100%;margin-top:18px;padding:14px;border:0;border-radius:12px;font-size:15px;font-weight:600;
background:linear-gradient(180deg,#4c8dff,#2563eb);color:#fff;cursor:pointer}
button:disabled{opacity:.5;cursor:default}
.key{margin-top:18px;padding:16px;border-radius:14px;background:#0f1b2e;border:1px dashed #3c5c8a;
font-family:ui-monospace,Consolas,monospace;font-size:18px;letter-spacing:.06em;text-align:center;word-break:break-all}
.note{margin-top:12px;font-size:12px;color:#7c93b1;line-height:1.5}
.err{color:#ff8f8f}
.hidden{display:none}
</style></head><body>
<div class="card">
<h1>KZ/VK · регистрация</h1>
<p class="sub">Ключ активации действует 24 часа и срабатывает один раз. После активации в приложении ключ становится недействительным.</p>
<label for="secret">Код доступа</label>
<input id="secret" type="password" autocomplete="off" placeholder="Код доступа владельца">
<button id="get">Получить ключ регистрации</button>
<div id="out" class="hidden"><div id="key" class="key"></div>
<div class="note">Откройте приложение → Настройки → Регистрация, вставьте этот ключ и ссылку на свой звонок VK, затем нажмите «Зарегистрировать».</div></div>
<div id="err" class="note err hidden"></div>
</div>
<script>
const btn=document.getElementById('get'),out=document.getElementById('out'),key=document.getElementById('key'),err=document.getElementById('err');
btn.onclick=async()=>{
 err.classList.add('hidden');out.classList.add('hidden');btn.disabled=true;btn.textContent='Получаем…';
 try{
  const r=await fetch('/api/key',{method:'POST',headers:{'Content-Type':'application/json'},
   body:JSON.stringify({secret:document.getElementById('secret').value})});
  const j=await r.json();
  if(!r.ok)throw new Error(j.error||'error');
  key.textContent=j.key;out.classList.remove('hidden');
 }catch(e){err.textContent=e.message==='bad_secret'?'Неверный код доступа.':e.message==='too_many_attempts'?'Слишком много попыток, подождите 5 минут.':'Не удалось получить ключ: '+e.message;err.classList.remove('hidden');}
 finally{btn.disabled=false;btn.textContent='Получить ключ регистрации';}
};
</script></body></html>
"""


class Handler(BaseHTTPRequestHandler):
    server_version = 'kzvk-enroll'
    sys_version = ''
    protocol_version = 'HTTP/1.1'

    def log_message(self, fmt, *args):
        log(self.address_string() + ' ' + (fmt % args))

    def send_json(self, code, payload):
        body = json.dumps(payload, ensure_ascii=False).encode()
        self.send_response(code)
        self.send_header('Content-Type', 'application/json; charset=utf-8')
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def read_body(self, limit):
        length = int(self.headers.get('Content-Length') or 0)
        if length < 0 or length > limit:
            raise ValueError('body_too_large')
        return self.rfile.read(length) if length else b''

    def do_GET(self):
        path = urlparse(self.path).path
        try:
            if path == '/':
                body = PAGE.encode()
                self.send_response(200)
                self.send_header('Content-Type', 'text/html; charset=utf-8')
                self.send_header('Cache-Control', 'no-store')
                self.send_header('Content-Length', str(len(body)))
                self.end_headers()
                self.wfile.write(body)
                return
            if path == '/healthz':
                self.send_json(200, {'ok': True})
                return
            if path == '/api/bench/status':
                self.send_json(200, bench_status())
                return
            if path == '/api/bench/ping':
                self.send_json(200, {'ok': True, 'time': int(time.time() * 1000)})
                return
            if path == '/api/bench/down':
                query = parse_qs(urlparse(self.path).query)
                size = min(max(int((query.get('bytes') or ['262144'])[0]), 1024), BENCH_MAX)
                payload = bytes(size)
                self.send_response(200)
                self.send_header('Content-Type', 'application/octet-stream')
                self.send_header('Cache-Control', 'no-store')
                self.send_header('Content-Length', str(len(payload)))
                self.end_headers()
                self.wfile.write(payload)
                return
            self.send_json(404, {'error': 'not_found'})
        except Exception as exc:
            log('GET error: ' + type(exc).__name__)
            self.send_json(400, {'error': type(exc).__name__})

    def do_POST(self):
        path = urlparse(self.path).path
        try:
            if path == '/api/bench/up':
                data = self.read_body(BENCH_MAX)
                self.send_json(200, {'ok': True, 'received': len(data)})
                return
            if path not in ('/api/key', '/api/activate'):
                self.send_json(404, {'error': 'not_found'})
                return
            payload = json.loads(self.read_body(BODY_MAX) or b'{}')
            if path == '/api/key':
                key = issue_key(str(payload.get('secret') or ''), self.address_string())
                self.send_json(200, {'ok': True, 'key': key, 'ttl_hours': KEY_TTL // 3600})
                return
            result = activate(str(payload.get('key') or ''), str(payload.get('vk_call_url') or ''),
                              str(payload.get('device_public_key') or ''), str(payload.get('device_name') or ''))
            self.send_json(200, result)
        except PermissionError as exc:
            code = str(exc) or 'forbidden'
            self.send_json(403, {'error': code})
        except ValueError as exc:
            self.send_json(400, {'error': str(exc) or 'invalid_request'})
        except Exception as exc:
            log('POST error: ' + type(exc).__name__ + ' ' + str(exc))
            traceback.print_exc(file=sys.stderr)
            self.send_json(500, {'error': str(exc) or type(exc).__name__})


def main():
    if os.geteuid() != 0:
        log('administrator_required')
        return 1
    for signum in (signal.SIGINT, signal.SIGTERM):
        signal.signal(signum, lambda *_: sys.exit(0))
    os.umask(0o077)
    STATE_DIR.mkdir(mode=0o700, exist_ok=True)
    LOCK_FILE.parent.mkdir(parents=True, exist_ok=True)
    server = ThreadingHTTPServer(LISTEN, Handler)
    server.daemon_threads = True
    log('listening on %s:%d' % LISTEN)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == '__main__':
    sys.exit(main())
