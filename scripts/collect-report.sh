#!/usr/bin/env bash
# Packs the mod's test reports into one file to hand over: latest.log and previous.log (what the last two runs did), coverage.md/json (what imported maps need that isn't
# done yet) and samples/ (a few of the game files that need it). Look inside before sharing: samples are game content and the logs hold file paths of this computer.
# Usage: scripts/collect-report.sh [output.tar.gz]     default: ./resonite-report.tar.gz
set -euo pipefail

case ${1:-} in -h|--help) sed -n '2,5p' "$0" | sed 's/^# \?//'; exit 0;; esac
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}/ResoniteSourceTools
out=${1:-resonite-report.tar.gz}
[[ -d $data/logs ]] || { echo "no reports yet in $data/logs; import something in Resonite first" >&2; exit 1; }

git -C "$repo" log -1 --format='%h %cd %s' > "$data/logs/version.txt" 2>/dev/null || true
tar -czf "$out" -C "$data" logs
echo "wrote $out ($(du -h "$out" | cut -f1))"
tar -tzf "$out" | grep -v '/$' | grep -v '/samples/' | sed 's/^/  /'
echo "  and $(tar -tzf "$out" | grep '/samples/' | grep -vc '/$' || true) sample files"
checks=$(cat "$data"/logs/latest.log 2>/dev/null | grep -c 'CHECK:' || true)
echo "the last run found $checks problem(s) by itself (CHECK lines in latest.log)"
