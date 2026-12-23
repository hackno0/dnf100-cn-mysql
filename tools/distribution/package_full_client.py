"""Prepare the current client assets without personal runtime state; split for GitHub Releases."""
from pathlib import Path
import argparse
import hashlib
import json
import time
import zipfile

root=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser();parser.add_argument('--client',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);args=parser.parse_args()
client=args.client.resolve();output=args.output.resolve();output.mkdir(parents=True,exist_ok=True)
archive=output/'client-assets.zip';manifest=output/'client-assets.json'
if manifest.exists():raise SystemExit('A recorded client package already exists; do not silently replace it')
exclude_dirs={'logs','log','screenshot','screenshots','replay','runtime','cookies','cache','crash','dumps','事务','合并记录'}
exclude_names={'remote100.json','remote100.source-reference.json','启动100测试服.cmd','启动100审查候选.cmd','laglog.txt','tbs.log'}
exclude_suffix={'.log','.dmp','.lock','.pml','.etl','.bak','.tmp'}
files=[];excluded=[]
for path in sorted(client.rglob('*')):
    if not path.is_file():continue
    rel=path.relative_to(client)
    if any(p.lower() in exclude_dirs for p in rel.parts[:-1]) or path.name.lower() in exclude_names or path.suffix.lower() in exclude_suffix:
        excluded.append(rel.as_posix());continue
    files.append((path,rel))
total=sum(p.stat().st_size for p,_ in files);done=0;last=time.monotonic()
print(json.dumps({'phase':'compress','files':len(files),'sourceBytes':total,'excluded':len(excluded)}),flush=True)
with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED,compresslevel=1,allowZip64=True) as bundle:
    for path,rel in files:
        bundle.write(path,'客户端/'+rel.as_posix());done+=path.stat().st_size
        if time.monotonic()-last>25:
            print(json.dumps({'phase':'compress','bytes':done,'total':total}),flush=True);last=time.monotonic()
parts=[];size=1024*1024*1024
with archive.open('rb') as source:
    for index in range(1,100):
        chunk=source.read(size)
        if not chunk:break
        path=output/f'client-assets.zip.{index:03}'
        path.write_bytes(chunk);parts.append({'file':path.name,'bytes':len(chunk),'sha256':hashlib.sha256(chunk).hexdigest()})
        print(json.dumps({'phase':'split','part':index,'bytes':len(chunk)}),flush=True)
record={'format':'concatenated-zip64','archiveBytes':archive.stat().st_size,'sourceBytes':total,'files':len(files),
    'pvfSha256':hashlib.file_digest((client/'Script.pvf').open('rb'),'sha256').hexdigest().upper(),
    'parts':parts,'excludedRuntimeAndPersonalFiles':excluded,'privateCredentialsIncluded':False}
manifest.write_text(json.dumps(record,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps({'completed':True,'manifest':str(manifest),'parts':len(parts),'bytes':record['archiveBytes']}),flush=True)
