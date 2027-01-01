#!/usr/bin/env bash
# Everything that has to pass before a push: all tests, the mod's build, and the packaged converter the way the mod loads it.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
dotnet test --nologo
own=${XDG_DATA_HOME:-$HOME/.local/share}/ResoniteSourceTools/dotnet # scripts/install-mod.sh puts a .NET 11 SDK here when there is none
if ! dotnet --list-sdks | grep -q '^11\.' && [[ -x $own/dotnet ]]; then export PATH=$own:$PATH DOTNET_ROOT=$own; fi
scripts/test-plugin.sh
