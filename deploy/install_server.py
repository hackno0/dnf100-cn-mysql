#!/usr/bin/env python3
"""Install a fresh isolated deployment; generated credentials stay on the new server."""
import argparse,base64,grp,hashlib,ipaddress,json,os,platform,pwd,re,secrets,shutil,subprocess,tarfile,time
from pathlib import Path

p=argparse.ArgumentParser()
p.add_argument('--host',required=True,help='IP or DNS name reachable by players')
p.add_argument('--bundle',type=Path,required=True)
p.add_argument('--prefix',type=Path,default=Path('/opt/dnf100'))
p.add_argument('--name',default='dnf100')
p.add_argument('--gateway-port',type=int,default=18443)
p.add_argument('--gm-port',type=int,default=18081)
p.add_argument('--mysql-port',type=int,default=33360)
p.add_argument('--native-address',default='127.0.0.1')
p.add_argument('--mysql-image',default='mysql:8.4')
a=p.parse_args()
if os.geteuid()!=0:raise SystemExit('Run this fresh install with sudo/root')
if platform.machine() not in ('x86_64','AMD64'):raise SystemExit('This release requires Linux x86_64')
if not re.fullmatch(r'[a-z][a-z0-9-]{2,30}',a.name):raise SystemExit('Invalid deployment name')
if not re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9.-]{0,252}',a.host):raise SystemExit('Use one IPv4 address or DNS hostname')
native=ipaddress.ip_address(a.native_address)
if native.version!=4 or not native.is_loopback:raise SystemExit('Native services must bind IPv4 loopback')
if any(n<1024 or n>65535 for n in (a.gateway_port,a.gm_port,a.mysql_port)) or len({a.gateway_port,a.gm_port,a.mysql_port})!=3:raise SystemExit('Use three distinct ports1024..65535')
prefix=a.prefix.resolve()
if not prefix.is_absolute() or prefix==Path('/'):raise SystemExit('Choose a dedicated absolute installation directory')
if (prefix/'installation.json').exists():raise SystemExit('This deployment already exists. Use its backup/update procedure; credentials were not changed')
if prefix.exists() and any(prefix.iterdir()):raise SystemExit('The installation directory must be new or empty; existing files were preserved')
bundle=a.bundle.resolve()
if not bundle.is_file():raise SystemExit('Server bundle is missing')
def run(args,**kw):return subprocess.run(args,check=True,**kw)
def missing_packages():
    required=['ca-certificates','libicu74','libssl3t64','libstdc++6','zlib1g']
    missing=[]
    for package in required:
        query=subprocess.run(['dpkg-query','-W','-f=${Status}',package],capture_output=True,text=True)
        if query.returncode or query.stdout.strip()!='install ok installed':missing.append(package)
    if not shutil.which('docker'):missing.append('docker.io')
    if not shutil.which('openssl'):missing.append('openssl')
    return missing
missing=missing_packages()
if missing:
    run(['apt-get','update']);run(['apt-get','install','-y',*missing])
run(['systemctl','enable','--now','docker'])
if subprocess.run(['docker','inspect',a.name+'-mysql'],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL).returncode==0:
    raise SystemExit('A container with this deployment name already exists; it was left untouched')
prefix.mkdir(parents=True,exist_ok=True)
with tarfile.open(bundle,'r:gz') as archive:
    if any(name.split('/',1)[0] not in {'core','resources','templates'} for name in archive.getnames()):raise SystemExit('Unexpected server bundle layout')
    archive.extractall(prefix,filter='data')
core=prefix/'core/FreshRoot';core.chmod(0o755)
assets=prefix/'resources/client';pvf=assets/'Script.pvf'
with pvf.open('rb') as source:pvf_hash=hashlib.file_digest(source,'sha256').hexdigest().upper()
resource_manifest=json.loads((assets/'extend/100CN管理/清单.json').read_text(encoding='utf-8-sig'))
if resource_manifest.get('AppliedPvfHash')!=pvf_hash:raise SystemExit('The bundled resource identity does not match its native manifest')
try:service_user=pwd.getpwnam(a.name)
except KeyError:
    run(['useradd','--system','--no-create-home','--shell','/usr/sbin/nologin',a.name]);service_user=pwd.getpwnam(a.name)
config=prefix/'config';config.mkdir(mode=0o750);work=prefix/'run';work.mkdir(mode=0o750)
state=work/'state';state.mkdir(mode=0o750);backups=prefix/'backups';backups.mkdir(mode=0o750)
cert=config/'server.crt';key=config/'server.key'
try:ipaddress.ip_address(a.host);san='IP:'+a.host
except ValueError:san='DNS:'+a.host
run(['openssl','req','-x509','-newkey','rsa:3072','-sha256','-days','825','-nodes','-keyout',str(key),'-out',str(cert),
    '-subj','/CN='+a.host,'-addext','subjectAltName='+san+',DNS:localhost,IP:127.0.0.1','-addext','extendedKeyUsage=serverAuth'],
    stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
root_password,app_password,gm_password=[secrets.token_hex(24) for _ in range(3)]
salt=secrets.token_bytes(16);derived=hashlib.pbkdf2_hmac('sha256',gm_password.encode(),salt,100000,32)
hashed='pbkdf2-sha256$100000$'+base64.b64encode(salt).decode()+'$'+base64.b64encode(derived).decode()
(config/'gm-credential.json').write_text(json.dumps({'username':'admin','passwordHash':hashed}))
(config/'mysql.env').write_text(f'MYSQL_ROOT_PASSWORD={root_password}\nMYSQL_DATABASE=dnf100\nMYSQL_USER=dnf100app\nMYSQL_PASSWORD={app_password}\nTZ=Asia/Shanghai\n')
connection=f'Server=127.0.0.1;Port={a.mysql_port};Database=dnf100;User ID=dnf100app;Password={app_password};SslMode=Disabled;Connection Timeout=5;Default Command Timeout=30;'
(config/'app.env').write_text('CN100_MYSQL_CONNECTION='+connection+'\n')
for file in config.iterdir():
    os.chown(file,0,service_user.pw_gid);file.chmod(0o600 if file.name=='mysql.env' else 0o640)
os.chown(config,0,service_user.pw_gid)
run(['docker','run','-d','--name',a.name+'-mysql','--label','dnf100.deployment='+a.name,'--restart','unless-stopped',
    '--env-file',str(config/'mysql.env'),'-p',f'127.0.0.1:{a.mysql_port}:3306','-v',a.name+'-mysql-data:/var/lib/mysql',
    '--log-opt','max-size=10m','--log-opt','max-file=3',a.mysql_image,'--innodb-flush-log-at-trx-commit=1','--sync-binlog=1'],stdout=subprocess.DEVNULL)
for attempt in range(120):
    ready=subprocess.run(['docker','exec',a.name+'-mysql','sh','-c','MYSQL_PWD="$MYSQL_PASSWORD" mysql -u "$MYSQL_USER" -D "$MYSQL_DATABASE" -Nse "SELECT 1"'],capture_output=True)
    if ready.returncode==0:break
    time.sleep(1)
else:raise SystemExit('The new MySQL container is not ready; its storage and configuration were retained')
shutil.copy2(prefix/'templates/channel_info.etc',work/'channel_info.etc')
shutil.copy2(prefix/'templates/activities.json',state/'activities.json')
settings={'publicAddress':'127.0.0.1','channelPort':7001,'gamePort':10019,'relayPort':20181,'gmPort':18081,'channelScriptPath':'channel_info.etc',
    'remote':{'enabled':True,'bindAddress':'0.0.0.0','nativeBindAddress':a.native_address,'port':a.gateway_port,
    'certificatePath':str(cert),'privateKeyPath':str(key),'pvfSha256':pvf_hash,'clientDirectory':str(assets),
    'registrationEnabled':True,'gmEnabled':True,'gmWebPort':a.gm_port,'gmCredentialPath':str(config/'gm-credential.json')}}
(work/'config.json').write_text(json.dumps(settings,ensure_ascii=False,indent=2))
for folder in (work,backups):
    os.chown(folder,service_user.pw_uid,service_user.pw_gid)
    for child in folder.rglob('*'):os.chown(child,service_user.pw_uid,service_user.pw_gid)
environment=os.environ.copy();environment['CN100_MYSQL_CONNECTION']=connection
def demote():os.setgid(service_user.pw_gid);os.setuid(service_user.pw_uid)
run([str(core),'initialize-db','--root',str(work)],cwd=work,env=environment,preexec_fn=demote,stdout=subprocess.DEVNULL)
unit=f'''[Unit]
Description=DNF100 MySQL game and test GM ({a.name})
After=network-online.target docker.service
Requires=docker.service
[Service]
User={a.name}
Group={a.name}
WorkingDirectory={work}
EnvironmentFile={config}/app.env
ExecStart={core} run --root {work}
ExecStop={core} stop --root {work}
Restart=on-failure
RestartSec=5
TimeoutStopSec=45
UMask=0027
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths={work} {backups}
[Install]
WantedBy=multi-user.target
'''
Path('/etc/systemd/system/'+a.name+'.service').write_text(unit)
run(['systemctl','daemon-reload']);run(['systemctl','enable','--now',a.name+'.service'])
for attempt in range(60):
    if (state/'ready').is_file():break
    time.sleep(1)
else:raise SystemExit('Game service did not become ready; inspect journalctl -u '+a.name)
der=subprocess.check_output(['openssl','x509','-in',str(cert),'-outform','DER'])
endpoint={'host':a.host,'port':a.gateway_port,'certificateSha256':hashlib.sha256(der).hexdigest().upper(),'pvfSha256':pvf_hash}
(prefix/'connection.json').write_text(json.dumps({'endpoint':endpoint,'gmUrl':f'https://{a.host}:{a.gm_port}/'},indent=2))
(config/'initial-access.json').write_text(json.dumps({'gmUrl':f'https://{a.host}:{a.gm_port}/','username':'admin','password':gm_password},indent=2))
(config/'initial-access.json').chmod(0o600)
record={'name':a.name,'prefix':str(prefix),'endpoint':endpoint,'gmUrl':f'https://{a.host}:{a.gm_port}/','mysqlContainer':a.name+'-mysql','credentials':str(config/'initial-access.json')}
(prefix/'installation.json').write_text(json.dumps(record,indent=2))
print(json.dumps({'ready':True,'connectionFile':str(prefix/'connection.json'),'publicCertificate':str(cert),
    'gmInitialAccessFile':str(config/'initial-access.json'),'ports':[a.gateway_port,a.gm_port]},indent=2))
