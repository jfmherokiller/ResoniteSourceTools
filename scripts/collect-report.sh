#!/usr/bin/env bash
# Packs the mod's test reports into one file to hand over: latest.log and previous.log (what the last two runs did), coverage.md/json (what imported maps need that isn't
# done yet) and samples/ (a few of the game files that need it). Look inside before sharing: samples are game content and the logs hold file paths of this computer.
# --resonite-log adds the end of Resonite's own last three logs, for when Resonite itself hung or crashed. Addresses, user and session IDs and your home folder's name are
# blanked, but names of users and worlds can still be in there: look before sharing.
# Maps that couldn't be imported, or that Resonite died on, are in it whole (samples/failed-maps, at most two). They make the file big; --no-maps leaves them out.
# Usage: scripts/collect-report.sh [--resonite-log] [--no-maps] [output.tar.gz]     default: ./resonite-report.tar.gz
set -euo pipefail

own= maps=1
while [[ ${1:-} == -* ]]; do
  case $1 in
    -h|--help) sed -n '2,7p' "$0" | sed 's/^# \?//'; exit 0;;
    --resonite-log) own=1;;
    --no-maps) maps=;;
    *) echo "unknown option $1; see --help" >&2; exit 1;;
  esac
  shift
done
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}/ResoniteSourceTools
out=${1:-resonite-report.tar.gz}
[[ -d $data/logs ]] || { echo "no reports yet in $data/logs; import something in Resonite first" >&2; exit 1; }

git -C "$repo" log -1 --format='%h %cd %s' > "$data/logs/version.txt" 2>/dev/null || true
rm -rf "$data/logs/resonite"
if [[ $own ]]; then
  resonite=${ResonitePath:-}
  for steam in "$HOME/.steam/steam" "$HOME/.steam/root" "$HOME/.local/share/Steam" "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"; do
    [[ -z $resonite && -f $steam/steamapps/libraryfolders.vdf ]] || continue
    while IFS= read -r lib; do
      [[ -z $resonite && -f $lib/steamapps/common/Resonite/FrooxEngine.dll ]] && resonite=$lib/steamapps/common/Resonite
    done < <(sed -n 's/.*"path"[[:space:]]*"\(.*\)".*/\1/p' "$steam/steamapps/libraryfolders.vdf")
  done
  [[ -d $resonite/Logs ]] || { echo "no Resonite logs found; set ResonitePath to Resonite's folder" >&2; exit 1; }
  mkdir -p "$data/logs/resonite"
  while IFS= read -r log; do
    tail -c 5000000 "$log" | sed -E -e "s#$HOME#~#g" -e 's/\b([0-9]{1,3}\.){3}[0-9]{1,3}\b/<address>/g' -e 's/([0-9a-fA-F]{1,4}:){4,7}[0-9a-fA-F]{1,4}/<address>/g' \
      -e 's/[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/<mail>/g' -e 's/\b[UGS]-[A-Za-z0-9_-]+/<id>/g' > "$data/logs/resonite/${log##*/}"
  done < <(find "$resonite/Logs" -maxdepth 1 -name '*.log' -printf '%T@ %p\n' | sort -rn | head -3 | cut -d' ' -f2-)
fi
leave=(--exclude='logs/importing-*.json')
[[ $maps ]] || leave+=(--exclude='logs/samples/failed-maps/*.bsp.gz') # the .txt still says what happened
tar -czf "$out" "${leave[@]}" -C "$data" logs
echo "wrote $out ($(du -h "$out" | cut -f1))"
tar -tzf "$out" | grep -v '/$' | grep -v '/samples/' | sed 's/^/  /'
while IFS= read -r map; do echo "  with a whole map that failed: ${map##*/} (game content: only send it to whoever fixes the bug)"; done < <(tar -tzf "$out" | grep '/failed-maps/.*\.bsp\.gz$' || true)
echo "  and $(tar -tzf "$out" | grep '/samples/' | grep -vc '/$' || true) sample files"
checks=$(cat "$data"/logs/latest.log 2>/dev/null | grep -c 'CHECK:' || true)
echo "the last run found $checks problem(s) by itself (CHECK lines in latest.log)"
