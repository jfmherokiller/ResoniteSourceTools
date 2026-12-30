#!/usr/bin/env bash
# Builds the mod, then runs the packaged converter the way the mod loads it. Needs the .NET 11 SDK. Extra arguments go to the mod build
# (e.g. -p:ResonitePath=/path/to/Resonite).
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build src/SourceImporter.Mod -c Release --nologo -v q "$@"
dotnet run --project tests/PluginSmoke -c Release -- src/SourceImporter.Mod/bin/plugin/ResoniteSourceImporter
