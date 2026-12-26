#!/usr/bin/env bash
# Puts the workflows in ./workflows into n8n, published, with JARVIS's key as their credential, and tells JARVIS about them.
# Run by deploy.sh, or by itself: sudo bash install-workflows.sh && sudo systemctl restart jarvis
# n8n is backed up first. One that's already there and the same is left alone; one that differs is replaced (n8n keeps the old version in its history).
set -Eeuo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); N=/opt/n8n; DB=/var/lib/docker/volumes/n8n_data/_data/database.sqlite; URL=http://127.0.0.1:5678
die() { echo "Workflows: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] || die "run it with sudo."
curl -fs -m5 -o /dev/null $URL/healthz/readiness || die "n8n isn't running."
X=$(mktemp -d /run/jarvis-flows.XXXXXX); trap 'rm -rf "$X"' EXIT; chmod 755 "$X"
cli() { docker compose -f $N/compose.yml run --rm --no-deps --pull never -T -v "$X:/x:ro" --entrypoint sh n8n -c "$1"; }

# state: one line per workflow: id, path, "same" (there, published, nothing to do), or its current version when that is exactly ours, or "-"
state() { python3 -I - "$DB" "$HERE/workflows" "$X" <<'P'
import sqlite3, json, glob, os, sys
c = sqlite3.connect('file:%s?mode=ro' % sys.argv[1], uri=True, timeout=10); c.row_factory = sqlite3.Row
if not c.execute("SELECT 1 FROM credentials_entity WHERE id='jarvisWebhookKey'").fetchone(): sys.exit("JARVIS's key isn't a credential in n8n")
key = lambda nodes: sorted((n['name'], n['type'], n['typeVersion'], json.dumps(n['parameters'], sort_keys=True), json.dumps(n.get('credentials'), sort_keys=True)) for n in nodes)
todo = []
for f in sorted(glob.glob(sys.argv[2] + '/*.json')):
    if f.endswith('registry.json'): continue
    w = json.load(open(f)); path = w['nodes'][0]['parameters']['path']
    hook = w['nodes'][0]
    if hook['typeVersion'] < 2.3 or hook['credentials']['httpHeaderAuth']['id'] != 'jarvisWebhookKey': sys.exit(f + ": older webhooks write JARVIS's key into n8n's data")
    r = c.execute('SELECT nodes, settings, versionId, activeVersionId FROM workflow_entity WHERE id = ?', (w['id'],)).fetchone()
    ours = r is not None and key(json.loads(r['nodes'])) == key(w['nodes']) and all(json.loads(r['settings'] or '{}').get(k) == v for k, v in w['settings'].items() if k.startswith('save'))
    # n8n answers with the version before until its publication queue is empty.
    live = c.execute('SELECT publishedVersionId FROM workflow_published_version WHERE workflowId = ?', (w['id'],)).fetchone()
    busy = c.execute("SELECT 1 FROM workflow_publication_outbox WHERE workflowId = ? AND status IN ('pending','in_progress')", (w['id'],)).fetchone()
    done = not busy and (live is None or live[0] == r['versionId']) if r else False
    if ours and done and r['activeVersionId'] == r['versionId']: print(w['id'], path, 'same')
    else: print(w['id'], path, r['versionId'] if ours else '-'); todo.append(w)
json.dump(todo, open(sys.argv[3] + '/todo.json', 'w')); os.chmod(sys.argv[3] + '/todo.json', 0o644)
P
}
state > "$X/before" || die "n8n's data couldn't be read; nothing was changed."
if grep -qv ' same$' "$X/before"; then
  systemctl start n8n-backup.service || die "n8n's backup failed; nothing was changed (journalctl -u n8n-backup)."
  echo "Workflows: n8n is backed up; installing $(grep -cv ' same$' "$X/before")…"
  cli "n8n import:workflow --input=/x/todo.json" > "$X/log" 2>&1 || { tail -5 "$X/log" >&2; die "n8n didn't take them."; }
  state > "$X/after"
  # Exactly the version just imported, never "the current one": an open editor tab may have saved something else in between.
  publish=$(while read -r id _ v; do [ "$v" = same ] || [ "$v" = - ] || echo "n8n publish:workflow --id=$id --versionId=$v;"; done < "$X/after")
  [ -z "$publish" ] || cli "$publish" >> "$X/log" 2>&1 || true
fi
bad=0; for _ in $(seq 40); do state > "$X/end"; grep -qv ' same$' "$X/end" || break; sleep 1; done
while read -r id path v; do
  # Published and guarded: without the key it answers 403, before it's published 404.
  code=0; for _ in $(seq 60); do code=$(curl -s -m5 -o /dev/null -w '%{http_code}' -X POST "$URL/webhook/$path" || true); [ "$code" = 403 ] && break; sleep 1; done
  if [ "$v" = same ] && [ "$code" = 403 ]; then echo "  ok    $path"; else echo "  FAIL  $path (HTTP $code, $v)"; bad=1; fi
done < "$X/end"
[ $bad = 0 ] || { grep -iE 'error|not ' "$X/log" 2>/dev/null | tail -5 >&2; die "not all are published."; }
install -d -o jarvis -g jarvis -m 750 /opt/jarvis/config/automations.d
install -o jarvis -g jarvis -m 640 "$HERE/workflows/registry.json" /opt/jarvis/config/automations.d/assistant.json
echo "Workflows: all published, and JARVIS knows them."
