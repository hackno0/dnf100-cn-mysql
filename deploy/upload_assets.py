"""Upload this delivery's volumes, resuming only verified GitHub assets."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor, as_completed
import argparse
import hashlib
import json
import subprocess
import time

p = argparse.ArgumentParser()
p.add_argument('--assets', type=Path, required=True)
p.add_argument('--repo', default='hackno0/dnf100-cn-mysql')
p.add_argument('--tag', default='v0.1.0-test')
p.add_argument('--workers', type=int, default=6, choices=range(1, 9))
a = p.parse_args()
if a.repo != 'hackno0/dnf100-cn-mysql':
    raise SystemExit('Only this newly authorized delivery repository is allowed')
folder = a.assets.resolve()
manifest_path = folder / 'client-assets.json'
manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
files = [{'file': manifest_path.name, 'bytes': manifest_path.stat().st_size,
          'sha256': hashlib.sha256(manifest_path.read_bytes()).hexdigest()},
         *manifest['parts']]
for item in files:
    path = folder / item['file']
    if path.parent != folder or not path.is_file() or path.stat().st_size != item['bytes']:
        raise SystemExit('Missing or incorrectly sized local volume: ' + item['file'])

releases = json.loads(subprocess.check_output([
    'gh', 'api', f'repos/{a.repo}/releases?per_page=100']))
matches = [x for x in releases if x['tag_name'] == a.tag]
if len(matches) != 1:
    raise SystemExit('The expected draft or published release was not found')
release = matches[0]
existing = {x['name']: x for x in release['assets']}
state = folder.parent / 'upload-progress.json'
completed = []
started = time.time()


def write_progress():
    record = {'completed': len(completed) == len(files)
              and all(x['uploaded'] for x in completed),
              'elapsed': time.time() - started, 'workers': a.workers,
              'uploaded': completed, 'total': len(files)}
    temporary = state.with_suffix('.tmp')
    temporary.write_text(json.dumps(record, indent=2), encoding='utf-8')
    temporary.replace(state)


def upload(item):
    old = existing.get(item['file'], {})
    if (old.get('state') == 'uploaded' and old.get('size') == item['bytes']
            and old.get('digest') == 'sha256:' + item['sha256']):
        return {'file': item['file'], 'bytes': item['bytes'],
                'uploaded': True, 'resumed': True}
    for attempt in range(4):
        result = subprocess.run([
            'gh', 'release', 'upload', a.tag, str(folder / item['file']),
            '--repo', a.repo, '--clobber'], capture_output=True, text=True,
            encoding='utf-8', errors='replace')
        if result.returncode == 0:
            return {'file': item['file'], 'bytes': item['bytes'], 'uploaded': True}
        time.sleep(min(5 * (attempt + 1), 20))
    return {'file': item['file'], 'uploaded': False, 'error': result.stderr[-700:]}


with ThreadPoolExecutor(max_workers=a.workers) as pool:
    for future in as_completed([pool.submit(upload, item) for item in files]):
        row = future.result()
        completed.append(row)
        write_progress()
        print(json.dumps(row), flush=True)
if any(not x['uploaded'] for x in completed):
    raise SystemExit(1)
