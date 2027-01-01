#!/usr/bin/env bash
# Plays a map's logic without Resonite and writes what happens to out/replay.log (tests/ResoniteSourceTools.Tests/MapReplay.cs).
#   scripts/replay.sh MAP.bsp [options]       the map in its game's own folder, so that models, scenes and sounds are found
#   --seconds 120                             how long (default 60)
#   --walk "15:-668,48,760;30:400,60,100"     where the player stands until each second; the last place stays
#   --input "10:relay.rockslide,Trigger"      an input at a second; more with ; between them (name,input,value)
#   --follow "alyx;physbox.rock.01a"          where these are, looked at every second, when it changed
set -euo pipefail
case ${1:-} in ''|-h|--help) sed -n '2,7p' "$0" | sed 's/^# \?//'; exit 0;; esac
[[ -f $1 ]] || { echo "no such map: $1" >&2; exit 1; }
REPLAY_MAP=$(realpath "$1"); export REPLAY_MAP; shift
while [[ $# -ge 2 ]]; do
  case $1 in
    --seconds) export REPLAY_SECONDS=$2;;
    --walk) export REPLAY_WALK=$2;;
    --input) export REPLAY_INPUT=$2;;
    --follow) export REPLAY_FOLLOW=$2;;
    *) echo "unknown option $1" >&2; exit 1;;
  esac
  shift 2
done
[[ $# -eq 0 ]] || { echo "$1 needs a value" >&2; exit 1; }
cd "$(dirname "${BASH_SOURCE[0]}")/.."
mkdir -p out
REPLAY_LOG=$PWD/out/replay.log; export REPLAY_LOG
rm -f "$REPLAY_LOG"
dotnet test --nologo -v q --filter MapReplay tests/ResoniteSourceTools.Tests || { echo "failed; what it wrote is in $REPLAY_LOG" >&2; exit 1; }
cat "$REPLAY_LOG"
