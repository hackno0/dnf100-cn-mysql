from pathlib import Path
import hashlib,json,os,shutil,tarfile,zipfile
root=Path(__file__).resolve().parents[1];out=root/'artifacts/distribution'
client=Path(os.environ['DNF100_RELEASE_CLIENT']);bridge=Path(os.environ['DNF100_RELEASE_BRIDGE']);runtime=Path(os.environ['DNF100_RELEASE_RUNTIME'])
linux=out/'linux';windows=out/'windows'
for source,name in [(client/'Script.pvf','resources/client/Script.pvf'),(client/'extend/100CN管理/清单.json','resources/client/extend/100CN管理/清单.json'),
    (root/'tests/fixtures/channel_info.etc','templates/channel_info.etc'),(root/'config/100cn-elf20220421.activities.json','templates/activities.json')]:
    target=linux/name;target.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(source,target)
def copy_program(source,target):
    for path in source.rglob('*'):
        rel=path.relative_to(source)
        if not path.is_file() or any(x.lower() in ('logs','log','state','cache') for x in rel.parts) or path.suffix.lower() in ('.log','.pdb','.lock'):continue
        dest=target/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(path,dest)
copy_program(bridge,windows/'服务端/单机通信');copy_program(runtime,windows/'服务端/运行库')
bridge_config=windows/'服务端/单机通信/Config/launcher.json'
config=json.loads(bridge_config.read_text(encoding='utf-8-sig'))
config.update(mode='online',clientDirectory='..\\..\\客户端',serverAddress='127.0.0.1:7001',server={'host':'127.0.0.1','port':7001})
config.pop('account',None)
config['serverDirectory']='..\\..\\服务端\\独立单机'
bridge_config.write_text(json.dumps(config,ensure_ascii=False,indent=2),encoding='utf-8')
for folder in ['服务端/独立单机/state','服务端/日志','客户端']: (windows/folder).mkdir(parents=True,exist_ok=True)
for source in ['配置连接.ps1','下载客户端.ps1']:
    shutil.copy2(root/'deploy'/source,windows/source)
shutil.copy2(root/'deploy/install_server.py',out/'install_server.py')
(windows/'启动登录器.cmd').write_bytes('@echo off\r\nstart "" "%~dp0DNF100Launcher.exe"\r\n'.encode('gbk'))
server=out/'dnf100-linux-server.tar.gz'
with tarfile.open(server,'w:gz',compresslevel=1) as archive:
    for path in linux.rglob('*'):
        if not path.is_file() or path.suffix=='.pdb':continue
        info=archive.gettarinfo(str(path),path.relative_to(linux).as_posix());info.mode=0o755 if path.name=='FreshRoot' else 0o644
        info.uid=info.gid=0;info.uname=info.gname=''
        with path.open('rb') as source:archive.addfile(info,source)
win=out/'dnf100-windows-access.zip'
with zipfile.ZipFile(win,'w',zipfile.ZIP_DEFLATED,compresslevel=1) as archive:
    for path in windows.rglob('*'):
        if path.is_file() and path.suffix!='.pdb':archive.write(path,path.relative_to(windows).as_posix())
rows=[]
for file in [server,win,out/'install_server.py']:
    with file.open('rb') as source:digest=hashlib.file_digest(source,'sha256').hexdigest()
    rows.append({'file':file.name,'bytes':file.stat().st_size,'sha256':digest})
(out/'release-files.json').write_text(json.dumps({'files':rows,'playerDataIncluded':False,'credentialsIncluded':False},indent=2))
print(json.dumps(rows))
