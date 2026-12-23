"""Check the export for obvious credentials and runtime files; report paths only."""
from pathlib import Path
import json,re,subprocess
root=Path(__file__).resolve().parents[1]
policy=json.loads((root/'PUBLIC_DISTRIBUTION.json').read_text(encoding='utf-8'))
prefixes=tuple(value.rstrip('/')+'/' for value in policy['sourceDirectories'])
allowed=set(policy['rootFiles'])
files=[Path(x) for x in subprocess.check_output(['git','ls-files','-z','--cached','--others','--exclude-standard'],cwd=root).decode().split('\0') if x]
patterns=[('private-key',re.compile(rb'-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----')),
    ('github-token',re.compile(rb'\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,})\b')),
    ('cloud-key',re.compile(rb'\bAKIA[0-9A-Z]{16}\b'))]
issues=[]
for rel in files:
    p=root/rel
    if not p.is_file():continue
    if rel.as_posix() not in allowed and not rel.as_posix().startswith(prefixes):
        issues.append({'file':rel.as_posix(),'type':'unlisted-public-path'});continue
    if any(x.lower() in {'.private','artifacts','bin','obj'} for x in rel.parts):issues.append({'file':rel.as_posix(),'type':'private-or-output-path'});continue
    if p.stat().st_size>100*1024*1024:issues.append({'file':rel.as_posix(),'type':'git-file-too-large'})
    if p.suffix.lower() in {'.zip','.gz','.nupkg','.png','.jpg','.webp','.ico','.dll','.exe'}:continue
    content=p.read_bytes()
    for kind,pattern in patterns:
        if pattern.search(content):issues.append({'file':rel.as_posix(),'type':kind})
print(json.dumps({'files':len(files),'issues':issues},ensure_ascii=True))
raise SystemExit(1 if issues else 0)
