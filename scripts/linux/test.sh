#!/bin/bash
# Builds everything and runs every test. The shared core and the tests are built first; then the server, the Windows app and the
# tests (split between six processes) go at the same time. Same tests as "dotnet run --project tests/Jarvis.Tests".
cd "$(dirname "$0")/../.." || exit 1
out=$(mktemp -d); trap 'rm -rf "$out"' EXIT
dotnet build tests/Jarvis.Tests -c Release -v q -nologo -clp:NoSummary || exit 1
builds=0; pids=()
for p in Jarvis.Server Jarvis.App Jarvis.Agent; do dotnet build "src/$p" -c Release -v q -nologo -clp:NoSummary --no-dependencies > "$out/build-$p" 2>&1 & pids+=($!); done
n=6; for i in $(seq $n); do JARVIS_TEST_PART=$i/$n dotnet tests/Jarvis.Tests/bin/Release/*/Jarvis.Tests.dll > "$out/$i" 2>&1 & done
for p in "${pids[@]}"; do wait "$p" || builds=1; done; wait
sort -u "$out"/build-* | grep -E 'error|warning'; [ $builds = 0 ] && echo "Server, Windows app and Windows agent built." || echo "A BUILD FAILED."
grep -hA2 '^FAIL' "$out"/[0-9]*; grep -L ' total\.$' "$out"/[0-9]* | sed 's/^/did not finish: /'
awk '/ total\.$/ {p+=$1; f+=$3; t+=$5; k++} END {printf "%d passed, %d failed, %d total, %d of '$n' parts.\n", p, f, t, k; exit (f>0 || k!='$n')}' "$out"/[0-9]* && [ $builds = 0 ]
