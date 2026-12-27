#!/usr/bin/env bash
# The library for the Android TV's remote control, androidtvremote2 (Apache 2.0), and the two it needs, in /opt/jarvis/tools/androidtv: plain Python files from
# PyPI, checked by SHA-256. The rest it uses, python3-cryptography and python3-gi, comes with Ubuntu. Run by deploy.sh and install-linux.sh, as root.
# Does nothing when it's there.
set -euo pipefail
TO=${1:-/opt/jarvis/tools/androidtv}; FROM=https://files.pythonhosted.org/packages
FILES="0c953122b4f56ff84646d619fd2ab0ce488d5452497a5e8d072dca906ff4327d c4/21/cae0b37ddb541ba7c5013da5a93a93be2b37a532761a99550cb41f83bf1a/androidtvremote2-0.3.3-py3-none-any.whl
abe311e527c862958650f9438e859c1fa7568a141b22abcd015e120e86a85695 bc/8a/340a1555ae33d7354dbca4faa54948d76d89a27ceef032c8c3bc661d003e/aiofiles-25.1.0-py3-none-any.whl
4bd055200f6efc2ce1a7bdfc73c9849092b2c12b3a3f6be4d39cc1d1c4a7331d f3/bc/b6e53029e29a62f5c1d0390027f4e05232454fa94a4dc888e99aaa7d78ae/protobuf-7.37.1-py3-none-any.whl"
MARK=$(sha256sum <<< "$FILES" | cut -d' ' -f1)
[ "$(cat "$TO/.version" 2>/dev/null)" != "$MARK" ] || exit 0
/usr/bin/python3 -I -c 'import cryptography, gi' 2>/dev/null || { echo "python3-cryptography and python3-gi are needed: sudo apt install python3-cryptography python3-gi" >&2; exit 1; }
echo "Getting the TV remote's library (androidtvremote2, 0.3 MB)…"
new=$(mktemp -d); trap 'rm -rf "$new"' EXIT; mkdir "$new/lib"
while read -r sum path; do
  curl -fsSL --retry 3 -o "$new/one.whl" "$FROM/$path"
  sha256sum -c --quiet <<< "$sum  $new/one.whl" >/dev/null 2>&1 || { echo "$(basename "$path") isn't the expected file; nothing was installed." >&2; exit 1; }
  /usr/bin/python3 -I -m zipfile -e "$new/one.whl" "$new/lib"
done <<< "$FILES"
echo "$MARK" > "$new/lib/.version"
install -d "$(dirname "$TO")"; rm -rf "$TO"; cp -r "$new/lib" "$TO"; chmod -R u=rwX,go=rX "$TO"
[ "$(id -u)" != 0 ] || chown -R jarvis:jarvis "$TO"
