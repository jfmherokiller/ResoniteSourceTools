#!/bin/bash
# Regenerates the per-game sections of docs/coverage.md: every map of each installed game through CLI `coverage`.
# Usage: scripts/coverage.sh <out dir> [game keys...]   (keys: hl2 ep1 ep2 lostcoast sdk_sourcetest sdk_hl2 sdk_episodic sdk_ep2 infra)
# Games come from SOURCE_GAMES_DIR (default: the shared Steam library). Missing games are skipped. Takes ~5 min for all.
set -u
C=${SOURCE_GAMES_DIR:-/mnt/steamdrive/SteamLibrary/steamapps/common}
ROOT=$(cd "$(dirname "$0")/.." && pwd)
OUT=${1:?usage: coverage.sh <out dir> [keys...]}; shift
mkdir -p "$OUT"
dotnet build "$ROOT/src/SourceImporter.Cli" -v q -nologo > "$OUT/build.log" 2>&1 || { echo "build failed, see $OUT/build.log"; exit 1; }
CLI="$ROOT/src/SourceImporter.Cli/bin/Debug/net10.0/SourceImporter.Cli.dll"
# The HL2 install ships no FGDs and SDK 2013 SP now only has portal.fgd; SDK 2013 MP's halflife2.fgd (+ base.fgd) is the same chain.
HLFGD="$C/Source SDK Base 2013 Multiplayer/bin/halflife2.fgd"
status=0
run() { key=$1; gi=$2; title=$3; shift 3
  if [ $# -gt 0 ] && [ "$1" = "--fgd" ] && [ ! -f "$2" ]; then shift 2; fi
  [ -f "$gi" ] || { echo "skip $key (no $gi)"; return; }
  dotnet "$CLI" coverage "$gi" --no-mounts --own --title "$title" --out "$OUT/$key.md" "$@" > "$OUT/$key.log" 2>&1
  rc=$?; echo "$key: $(tail -1 "$OUT/$key.log") (exit $rc)"; [ $rc -eq 0 ] || status=1
}
keys=${*:-hl2 ep1 ep2 lostcoast sdk_sourcetest sdk_hl2 sdk_episodic sdk_ep2 infra}
for k in $keys; do
  case $k in
    hl2) run hl2 "$C/Half-Life 2/hl2/gameinfo.txt" "Half-Life 2 (hl2)" --fgd "$HLFGD" ;;
    ep1) run ep1 "$C/Half-Life 2/episodic/gameinfo.txt" "Half-Life 2: Episode One (episodic)" --fgd "$HLFGD" ;;
    ep2) run ep2 "$C/Half-Life 2/ep2/gameinfo.txt" "Half-Life 2: Episode Two (ep2)" --fgd "$HLFGD" ;;
    lostcoast) run lostcoast "$C/Half-Life 2/lostcoast/gameinfo.txt" "Half-Life 2: Lost Coast" --fgd "$HLFGD" ;;
    sdk_sourcetest) run sdk_sourcetest "$C/Source SDK Base 2013 Singleplayer/sourcetest/gameinfo.txt" "SDK 2013 SP sourcetest" --fgd "$HLFGD" ;;
    sdk_hl2) run sdk_hl2 "$C/Source SDK Base 2013 Singleplayer/hl2/gameinfo.txt" "SDK 2013 SP hl2" --fgd "$HLFGD" ;;
    sdk_episodic) run sdk_episodic "$C/Source SDK Base 2013 Singleplayer/episodic/gameinfo.txt" "SDK 2013 SP episodic" --fgd "$HLFGD" ;;
    sdk_ep2) run sdk_ep2 "$C/Source SDK Base 2013 Singleplayer/ep2/gameinfo.txt" "SDK 2013 SP ep2" --fgd "$HLFGD" ;;
    infra) run infra "$C/infra/infra/gameinfo.txt" "INFRA" ;;
    *) echo "unknown key $k"; status=1 ;;
  esac
done
exit $status
