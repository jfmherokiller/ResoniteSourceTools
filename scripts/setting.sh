#!/usr/bin/env bash
# Shows or changes the mod's settings (the file Resonite's loader writes on its first start). Close Resonite before changing one.
#   scripts/setting.sh                          all settings
#   scripts/setting.sh Maps.Characters          one
#   scripts/setting.sh Maps.Characters false    change it
set -euo pipefail

case ${1:-} in -h|--help) sed -n '2,5p' "$0" | sed 's/^# \?//'; exit 0;; esac
cfg=${RST_CONFIG:-}
if [[ -z $cfg ]]; then
  for dir in "${ResonitePath:-}" /mnt/steamdrive/SteamLibrary/steamapps/common/Resonite "$HOME/.steam/steam/steamapps/common/Resonite" "$HOME/.local/share/Steam/steamapps/common/Resonite"; do
    [[ -n $dir && -f $dir/BepInEx/config/jfmherokiller.ResoniteSourceImporter.cfg ]] && { cfg=$dir/BepInEx/config/jfmherokiller.ResoniteSourceImporter.cfg; break; }
  done
fi
[[ -n $cfg && -f $cfg ]] || { echo "no settings file yet: start Resonite with the mod once, or set ResonitePath to its folder" >&2; exit 1; }

show() { awk -F' = ' '/^\[/ { s = substr($0, 2, length($0) - 2) } /^[A-Za-z]+ =/ { sub(/ =$/, "", $1); v = $0; sub(/^[A-Za-z]+ = ?/, "", v); print s "." $1 " = " v }' "$cfg"; }

if [[ $# -eq 0 ]]; then show; exit; fi
[[ $1 == *.* ]] || { echo "write it as Section.Name, like Maps.Characters" >&2; exit 1; }
show | grep -q "^${1//./\\.} = " || { echo "no setting '$1'; there are:" >&2; show >&2; exit 1; }
if [[ $# -ge 2 ]]; then
  pgrep -f 'Resonite(\.dll|\.exe|$)' > /dev/null 2>&1 && echo "Resonite seems to be running; it may write its own value back when it closes" >&2
  tmp=$(mktemp)
  section=${1%%.*} name=${1#*.} value=$2 awk '
    /^\[/ { s = substr($0, 2, length($0) - 2); sub(/\]?\r?$/, "", s) }
    s == ENVIRON["section"] && index($0, ENVIRON["name"] " =") == 1 { print ENVIRON["name"] " = " ENVIRON["value"]; next }
    { print }' "$cfg" > "$tmp"
  cat "$tmp" > "$cfg"
  rm -f "$tmp"
fi
show | grep "^${1//./\\.} = "
