#!/usr/bin/env bash
# The model that looks through the cameras, in /opt/jarvis/models/vision. Ollama downloads it (about 1.9 GB, once) and checks it; JARVIS gets the same
# files by hard link, so they take no extra room. Run by deploy.sh and install-linux.sh, as root. Does nothing when it's there.
set -euo pipefail
NAME=qwen3-vl; TAG=2b-instruct; TO=${1:-/opt/jarvis/models/vision}
[ ! -s "$TO/model.gguf" ] || [ ! -s "$TO/eyes.gguf" ] || exit 0
[ "$(id -u)" = 0 ] || { echo "run it as root" >&2; exit 1; }
echo "Getting the vision model ($NAME:$TAG)…"
ollama list | grep -q "^$NAME:$TAG " || ollama pull "$NAME:$TAG"
store=""; for d in /usr/share/ollama/.ollama/models /var/lib/ollama/.ollama/models /root/.ollama/models; do [ ! -f "$d/manifests/registry.ollama.ai/library/$NAME/$TAG" ] || { store=$d; break; }; done
[ -n "$store" ] || { echo "Ollama has $NAME:$TAG, but its files weren't found." >&2; exit 1; }
install -d -o jarvis -g jarvis "$TO"
python3 -I - "$store/manifests/registry.ollama.ai/library/$NAME/$TAG" <<'P' | while read -r file blob; do
import json, sys
for layer in json.load(open(sys.argv[1]))['layers']:
    kind = layer['mediaType'].rsplit('.', 1)[-1]
    if kind in ('model', 'projector'): print({'model': 'model.gguf', 'projector': 'eyes.gguf'}[kind], layer['digest'].replace(':', '-'))
P
  ln -f "$store/blobs/$blob" "$TO/$file" 2>/dev/null || cp "$store/blobs/$blob" "$TO/$file"
  sudo -u jarvis test -r "$TO/$file" || { rm -f "$TO/$file"; install -m 0644 "$store/blobs/$blob" "$TO/$file"; }
done
[ -s "$TO/model.gguf" ] && [ -s "$TO/eyes.gguf" ] || { echo "the vision model's files aren't complete" >&2; exit 1; }
