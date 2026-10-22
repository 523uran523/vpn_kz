import base64
import copy
import hashlib
import ipaddress
import json
import os
import signal
from pathlib import Path
import stat
import subprocess
import tempfile
import time

ROOT = Path('/home/prox/kzvk-android-20261015')
CONFIG = Path('/etc/kz-vk-tunnel/backend.json')
ENGINE = Path('/opt/kz-vk-tunnel/bin/sing-box')
BACKEND = 'kz-vk-backend.service'
RELAY = 'kz-vk-relay.service'
ORDINARY = 'sing-box.service'
ADDRESS = '10.77.77.3/32'


def run(*args, timeout=20):
    return subprocess.run(args, capture_output=True, text=True, timeout=timeout,
                          env={'PATH':'/usr/sbin:/usr/bin:/sbin:/bin','LC_ALL':'C'})


def require(condition, code):
    if not condition:
        raise RuntimeError(code)


def show(unit):
    p=run('systemctl','show',unit,'-p','ActiveState','-p','MainPID','-p','NRestarts',
          '-p','ExecMainStartTimestampMonotonic','-p','Requires','-p','BindsTo','-p','PartOf','-p','PropagatesStopTo')
    require(p.returncode==0,'service_inspection_failed')
    return dict(line.split('=',1) for line in p.stdout.splitlines() if '=' in line)


def ordinary_snapshot():
    s=show(ORDINARY)
    require(s.get('ActiveState')=='active' and int(s.get('MainPID','0'))>0,'ordinary_not_active')
    pid=s['MainPID']
    hashes={}
    command=Path('/proc/'+pid+'/cmdline').read_bytes().split(b'\0')
    for i,arg in enumerate(command[:-1]):
        if arg in (b'-c',b'--config'):
            p=Path(os.fsdecode(command[i+1]))
            require(p.is_absolute() and p.is_file(),'ordinary_config_unavailable')
            hashes[str(p)]=hashlib.sha256(p.read_bytes()).hexdigest()
        elif arg in (b'-C',b'--config-directory'):
            directory=Path(os.fsdecode(command[i+1]))
            require(directory.is_absolute() and directory.is_dir(),'ordinary_config_directory_unavailable')
            files=sorted(directory.rglob('*.json'))
            require(1<=len(files)<=64,'ordinary_config_directory_unexpected')
            for p in files:hashes[str(p)]=hashlib.sha256(p.read_bytes()).hexdigest()
    require(bool(hashes),'ordinary_config_not_identified')
    return {k:s[k] for k in ('ActiveState','MainPID','NRestarts','ExecMainStartTimestampMonotonic')},hashes


def root_regular(path):
    info=path.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_uid==0 and not info.st_mode&0o022,'unsafe_root_file')
    for parent in path.parents:
        st=parent.lstat()
        require(stat.S_ISDIR(st.st_mode) and st.st_uid==0 and not st.st_mode&0o022,'unsafe_root_directory')


def make_candidate(config, request):
    key=request.get('public_key','')
    raw=base64.b64decode(key,validate=True)
    require(len(raw)==32 and raw!=bytes(32),'invalid_phone_public_key')
    require(request.get('proposed_allowed_ips')==[ADDRESS],'unexpected_phone_address')
    endpoints=config.get('endpoints',[])
    require(len(endpoints)==1,'unexpected_endpoints')
    endpoint=endpoints[0]
    require(endpoint.get('type')=='wireguard' and endpoint.get('system') is False,'unexpected_backend_type')
    require(endpoint.get('listen_port')==51888 and endpoint.get('address')==['10.77.77.1/32'],'unexpected_backend_endpoint')
    peers=endpoint.get('peers',[])
    require(isinstance(peers,list) and 1<=len(peers)<=64,'unexpected_peer_list')
    owner=[p for p in peers if p.get('allowed_ips')==['10.77.77.2/32']]
    require(len(owner)==1 and owner[0].get('public_key')!=key,'owner_peer_not_preserved')
    matching=[p for p in peers if p.get('public_key')==key]
    if matching:
        require(len(matching)==1 and matching[0].get('allowed_ips')==[ADDRESS],'phone_key_conflict')
        return config,False
    target=ipaddress.ip_network(ADDRESS)
    for peer in peers:
        for prefix in peer.get('allowed_ips',[]):
            network=ipaddress.ip_network(prefix,strict=False)
            require(network.version!=4 or not network.overlaps(target),'phone_address_occupied')
    candidate=copy.deepcopy(config)
    candidate['endpoints'][0]['peers'].append({'public_key':key,'allowed_ips':[ADDRESS]})
    original=copy.deepcopy(candidate)
    original['endpoints'][0]['peers'].pop()
    require(original==config,'unexpected_configuration_change')
    return candidate,True


def atomic_config(data):
    fd,name=tempfile.mkstemp(prefix='.android-peer-',dir=CONFIG.parent)
    try:
        os.fchmod(fd,0o600)
        with os.fdopen(fd,'wb') as output:
            output.write(data)
            output.flush()
            os.fsync(output.fileno())
        os.replace(name,CONFIG)
        dirfd=os.open(CONFIG.parent,os.O_RDONLY|os.O_DIRECTORY)
        try:os.fsync(dirfd)
        finally:os.close(dirfd)
    finally:
        if os.path.exists(name):os.unlink(name)


def restore_vk(relay_was_active):
    require(run('systemctl','restart',BACKEND,timeout=30).returncode==0,'vk_backend_restart_failed')
    if relay_was_active and show(RELAY).get('ActiveState')!='active':
        require(run('systemctl','start',RELAY,timeout=20).returncode==0,'vk_relay_restore_failed')
    require(show(BACKEND).get('ActiveState')=='active','vk_backend_not_active')
    if relay_was_active:require(show(RELAY).get('ActiveState')=='active','vk_relay_not_active')


def receipt(value):
    destination=ROOT/'receipt.json'
    fd=os.open(destination,os.O_WRONLY|os.O_CREAT|os.O_EXCL|os.O_NOFOLLOW,0o644)
    os.fchmod(fd,0o644)
    with os.fdopen(fd,'w',encoding='utf-8') as output:
        json.dump(value,output,indent=2)
        output.write('\n')


def main():
    require(os.name=='posix' and os.geteuid()==0,'administrator_required')
    import fcntl
    def interrupted(signum,frame):raise RuntimeError('administrator_command_interrupted')
    for signum in (signal.SIGINT,signal.SIGTERM,signal.SIGHUP):signal.signal(signum,interrupted)
    os.umask(0o077)
    require(not (ROOT/'receipt.json').exists(),'receipt_already_exists')
    root_regular(CONFIG)
    root_regular(ENGINE)
    lockfd=os.open('/run/lock/kz-vk-android-peer.lock',os.O_WRONLY|os.O_CREAT|os.O_NOFOLLOW,0o600)
    fcntl.flock(lockfd,fcntl.LOCK_EX|fcntl.LOCK_NB)
    before=ordinary_snapshot()
    for service in (BACKEND,RELAY):
        s=show(service)
        require(s.get('ActiveState')=='active','vk_service_not_active')
        for relation in ('Requires','BindsTo','PartOf','PropagatesStopTo'):
            require(ORDINARY not in s.get(relation,'').split(),'ordinary_dependency_detected')
    ordinary_properties=show(ORDINARY)
    for relation in ('Requires','BindsTo','PartOf'):
        require(not ({BACKEND,RELAY}&set(ordinary_properties.get(relation,'').split())),'ordinary_reverse_dependency_detected')
    old=CONFIG.read_bytes()
    config=json.loads(old)
    request_path=ROOT/'request.json'
    st=request_path.lstat()
    require(stat.S_ISREG(st.st_mode) and st.st_size<65536,'unsafe_request')
    request=json.loads(request_path.read_text(encoding='utf-8'))
    candidate,changed=make_candidate(config,request)
    backup=None
    if changed:
        new=(json.dumps(candidate,indent=2)+'\n').encode()
        fd,check_path=tempfile.mkstemp(prefix='.android-check-',dir=CONFIG.parent)
        try:
            os.fchmod(fd,0o600)
            with os.fdopen(fd,'wb') as output:output.write(new)
            require(run(str(ENGINE),'check','-c',check_path,timeout=20).returncode==0,'candidate_check_failed')
        finally:os.unlink(check_path)
        require(ordinary_snapshot()==before,'ordinary_changed_before_apply')
        require(CONFIG.read_bytes()==old,'vk_config_changed_before_apply')
        backup_dir=Path('/var/backups')/('kz-vk-android-'+time.strftime('%Y%m%d-%H%M%S'))
        backup_dir.mkdir(mode=0o700)
        backup=backup_dir/'backend.json'
        fd=os.open(backup,os.O_WRONLY|os.O_CREAT|os.O_EXCL|os.O_NOFOLLOW,0o600)
        with os.fdopen(fd,'wb') as output:output.write(old)
        try:
            atomic_config(new)
            restore_vk(True)
            require(ordinary_snapshot()==before,'ordinary_changed_during_apply')
            require(json.loads(CONFIG.read_bytes())==candidate,'applied_config_mismatch')
        except Exception:
            atomic_config(old)
            restore_vk(True)
            raise RuntimeError('enrollment_failed_vk_config_restored') from None
    require(ordinary_snapshot()==before,'ordinary_changed_after_apply')
    result={'ok':True,'phone_peer_registered':True,'changed':changed,'address':ADDRESS,
            'ordinary_unchanged':True,'ordinary_pid':before[0]['MainPID'],
            'vk_backend_active':show(BACKEND).get('ActiveState')=='active',
            'vk_relay_active':show(RELAY).get('ActiveState')=='active',
            'backup':str(backup) if backup else None,'phone_vpn_started':False,
            'verified':'Server configuration and service integrity only; phone VPN not activated.'}
    receipt(result)
    print('PHONE_PEER_PREPARED. Ordinary VPN unchanged. Phone VPN not started.')


if __name__=='__main__':
    try:main()
    except Exception as e:
        message=str(e) if isinstance(e,RuntimeError) else type(e).__name__
        print('FAILED: '+message)
        raise SystemExit(1)
