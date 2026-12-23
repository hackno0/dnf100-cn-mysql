"""Export only this public distribution's explicitly listed source tree."""
from pathlib import Path
import argparse
import json
import shutil
import subprocess

root=Path(__file__).resolve().parents[2]
parser=argparse.ArgumentParser()
parser.add_argument('--output',type=Path,required=True)
args=parser.parse_args()
policy=json.loads((root/'PUBLIC_DISTRIBUTION.json').read_text(encoding='utf-8'))
if policy['repository']!='hackno0/dnf100-cn-mysql':raise SystemExit('Unexpected public source policy')
target=args.output.resolve()
if target==root or root in target.parents and 'artifacts' not in target.relative_to(root).parts:
    raise SystemExit('Choose a separate empty output directory')
if target.exists() and any(target.iterdir()):raise SystemExit('Output must be new or empty')
names=[name for name in subprocess.check_output(['git','ls-files','-z'],cwd=root).decode().split('\0') if name]
prefixes=tuple(value.rstrip('/')+'/' for value in policy['sourceDirectories'])
allowed=set(policy['rootFiles'])
unexpected=[name for name in names if name not in allowed and not name.startswith(prefixes)]
if unexpected:raise SystemExit('Unlisted source paths; export refused')
subprocess.run(['python',str(root/'deploy/verify_source.py')],cwd=root,check=True)
target.mkdir(parents=True,exist_ok=True)
for name in names:
    source=root/name
    if not source.is_file():continue
    dest=target/name;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(source,dest)
subprocess.run(['git','init','-b','main'],cwd=target,check=True)
print(json.dumps({'repository':str(target),'files':len(names),'historyCopied':False}))
