#!/usr/bin/env python3
"""Operate only the named installation; never read another server's credentials."""
from pathlib import Path
import argparse,json,os,pwd,subprocess
from datetime import datetime,timezone
p=argparse.ArgumentParser();p.add_argument('action',choices=['status','start','stop','restart','backup','inspect-backup']);p.add_argument('--installation',type=Path,default=Path('/opt/dnf100'));p.add_argument('--input',type=Path);a=p.parse_args()
root=a.installation.resolve();info=json.loads((root/'installation.json').read_text());name=info['name']
if info['prefix']!=str(root):raise SystemExit('Installation marker and requested path differ')
if a.action in ('status','start','stop','restart'):subprocess.run(['systemctl',a.action,name+'.service'],check=True);raise SystemExit(0)
if os.geteuid()!=0:raise SystemExit('Backup commands require sudo/root to load the local service environment')
env=os.environ.copy()
for line in (root/'config/app.env').read_text().splitlines():
    key,value=line.split('=',1);env[key]=value
user=pwd.getpwnam(name)
def demote():os.setgid(user.pw_gid);os.setuid(user.pw_uid)
cmd=[str(root/'core/FreshRoot')]
if a.action=='backup':
    output=root/'backups'/('dnf100-'+datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')+'.zip')
    cmd+=['backup-mysql','--root',str(root/'run'),'--output',str(output)]
else:
    if a.input is None:raise SystemExit('Pass --input to inspect a backup')
    cmd+=['inspect-backup','--root',str(root/'run'),'--input',str(a.input.resolve())]
active=subprocess.run(['systemctl','is-active','--quiet',name+'.service']).returncode==0
if active:subprocess.run(['systemctl','stop',name+'.service'],check=True)
try:subprocess.run(cmd,cwd=root/'run',env=env,preexec_fn=demote,check=True)
finally:
    if active:subprocess.run(['systemctl','start',name+'.service'],check=True)
