#!/usr/bin/env python3
"""Copies n8n's database (safely, while it runs), its encryption key and its files to /var/backups/n8n. Keeps the last 14.
Records of past runs are left out: they hold what was sent to a webhook, and a restore doesn't need them. If Jarvis's secret turns up in
plain text in n8n's data, the backup is still made (without it) but the job fails, so it's noticed.
Restore: stop n8n, unpack a copy into the n8n_data volume (owner 1000:1000), start n8n. The copies hold secrets: root only."""
import os, sqlite3, sys, tarfile, tempfile, time
SRC = sys.argv[1] if len(sys.argv) > 1 else '/var/lib/docker/volumes/n8n_data/_data'
OUT = sys.argv[2] if len(sys.argv) > 2 else '/var/backups/n8n'
KEEP = 14
SECRET = sys.argv[3] if len(sys.argv) > 3 else '/opt/jarvis/n8n.key'
key = open(SECRET, 'rb').read().strip() if os.path.exists(SECRET) else b''
leaks = []
def holds(path):
    with open(path, 'rb') as f: return len(key) >= 32 and key in f.read()
os.umask(0o077)
os.makedirs(OUT, mode=0o700, exist_ok=True)
name = os.path.join(OUT, time.strftime('n8n-%Y%m%d-%H%M%S.tar.gz'))
if not os.path.exists(os.path.join(SRC, 'config')):
    sys.exit('no config file with the encryption key: nothing saved')
with tempfile.TemporaryDirectory(dir=OUT) as tmp:
    copy = os.path.join(tmp, 'database.sqlite')
    a = sqlite3.connect('file:%s?mode=ro' % os.path.join(SRC, 'database.sqlite'), uri=True, timeout=60)
    b = sqlite3.connect(copy)
    a.backup(b); a.close()
    if holds(copy): leaks.append('database')
    b.execute('PRAGMA journal_mode=DELETE'); b.execute('PRAGMA foreign_keys=ON'); b.execute('PRAGMA secure_delete=ON')
    b.execute('DELETE FROM execution_data'); b.execute('DELETE FROM execution_entity'); b.commit(); b.execute('VACUUM')
    state = b.execute('PRAGMA integrity_check').fetchone()[0]
    tables = b.execute("SELECT count(*) FROM sqlite_master WHERE type='table'").fetchone()[0]
    b.close()
    if state != 'ok' or tables == 0:
        sys.exit('the copy is not sound (%s, %d tables): nothing saved' % (state, tables))
    if holds(copy): sys.exit("Jarvis's secret is in n8n's database outside the run records: nothing saved")
    def keep(info):
        p = os.path.join(SRC, info.name)
        if os.path.isfile(p) and holds(p): leaks.append(info.name); return None
        return info
    part = os.path.join(tmp, 'part')
    with tarfile.open(part, 'w:gz') as t:
        t.add(copy, 'database.sqlite')
        for extra in ('config', 'storage'):
            if os.path.exists(os.path.join(SRC, extra)):
                t.add(os.path.join(SRC, extra), extra, filter=keep)
    os.rename(part, name)
old = sorted(f for f in os.listdir(OUT) if f.startswith('n8n-') and f.endswith('.tar.gz'))[:-KEEP]
for f in old:
    os.remove(os.path.join(OUT, f))
print('saved %s (%d KB, %d tables, integrity ok)' % (name, os.path.getsize(name) // 1024, tables))
if leaks:
    sys.exit("WARNING: Jarvis's secret is in plain text in n8n's data (%s). It isn't in the backup. Is the Webhook node older than version 2.3?" % ', '.join(leaks))
