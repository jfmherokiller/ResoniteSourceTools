#!/usr/bin/env bash
# Builds the drag-and-drop mod from this checkout and installs it into Resonite on Linux, with everything it needs:
# BepisLoader (BepInEx for Resonite) and its dependencies from Thunderstore, the loader's LinuxBootstrap.sh, hookfxr switched on,
# and a private .NET 11 SDK when none is installed. Safe to run again: after git pull, or after a Resonite update.
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: scripts/install-mod.sh [options]
  --resonite DIR   Resonite folder (the one with FrooxEngine.dll); default: $ResonitePath, then every Steam library
  --repair         only fix the loader's startup files (Resonite updates put the stock LinuxBootstrap.sh back); no build
  --check          change nothing; report what is installed and what the last run's log says
  --uninstall      remove this mod (the loader and other mods stay)
  --force          don't stop when Resonite seems to be running
  -h, --help       this text
EOF
}

repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
mod=ResoniteSourceImporter
api=https://thunderstore.io/api/experimental/package
data=${XDG_DATA_HOME:-$HOME/.local/share}/ResoniteSourceTools

say()  { printf '\033[1;36m==>\033[0m %s\n' "$*"; }
ok()   { printf '  \033[32mok\033[0m    %s\n' "$*"; }
bad()  { printf '  \033[31mFAIL\033[0m  %s\n' "$*"; problems=$((problems + 1)); }
die()  { printf '\033[1;31merror:\033[0m %s\n' "$*" >&2; exit 1; }
problems=0

action=install resonite=${ResonitePath:-} force=
while (($#)); do
  case $1 in
    --resonite) [[ $# -ge 2 ]] || die "--resonite needs a folder"; resonite=$2; shift ;;
    --repair|--check|--uninstall) action=${1#--} ;;
    --force) force=1 ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "unknown option $1" ;;
  esac
  shift
done

# --- find Resonite -----------------------------------------------------------------------------------------------------------

find_resonite() {
  local vdf lib
  for vdf in "$HOME/.steam/steam" "$HOME/.local/share/Steam" "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"; do
    [[ -f $vdf/steamapps/common/Resonite/FrooxEngine.dll ]] && { echo "$vdf/steamapps/common/Resonite"; return; }
    [[ -f $vdf/steamapps/libraryfolders.vdf ]] || continue
    while IFS= read -r lib; do
      [[ -f $lib/steamapps/common/Resonite/FrooxEngine.dll ]] && { echo "$lib/steamapps/common/Resonite"; return; }
    done < <(sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*\r\{0,1\}$/\1/p' "$vdf/steamapps/libraryfolders.vdf")
  done
  return 0
}
[[ -n $resonite ]] || resonite=$(find_resonite)
[[ -n $resonite ]] || die "Resonite not found in any Steam library; pass --resonite DIR"
[[ -f $resonite/FrooxEngine.dll ]] || die "$resonite has no FrooxEngine.dll"
resonite=$(cd "$resonite" && pwd)
plugins=$resonite/BepInEx/plugins
say "Resonite: $resonite"

# The mod and the loader need the .NET 11 builds of Resonite (2026.11.30+).
if grep -qE '"tfm" *: *"net([5-9]|10)\.' "$resonite/Renderite.Host.runtimeconfig.json" 2>/dev/null; then
  printf '\033[1;33mwarning:\033[0m this Resonite looks older than 2026.11.30 (not .NET 11); update it in Steam or the mod will not load\n' >&2
fi

running() { # by program name first, so editors and shells that only mention these files don't count
  pgrep -x 'Renderite\..*|Resonite.*' >/dev/null 2>&1 || pgrep -x -a dotnet 2>/dev/null | grep -qE 'Renderite\.Host\.dll|BepisLoader\.dll'
}
if [[ $action != check && -z $force ]] && running; then
  die "Resonite is running; close it first (or pass --force)"
fi

# --- downloads ---------------------------------------------------------------------------------------------------------------

work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
fetch() { curl -fsSL --retry 3 --connect-timeout 20 -o "$2" "$1" || die "download failed: $1"; }

extract() { # zip, directory
  mkdir -p "$2"
  if command -v unzip >/dev/null; then unzip -q -o "$1" -d "$2"
  elif command -v bsdtar >/dev/null; then bsdtar -xf "$1" -C "$2"
  elif command -v python3 >/dev/null; then python3 -m zipfile -e "$1" "$2"
  else die "need unzip, bsdtar or python3 to unpack downloads"; fi
}

latest_version() { # namespace, name
  curl -fsSL --retry 3 --connect-timeout 20 "$api/$1/$2/" | tr -d '\n' | sed -n 's/.*"latest" *: *{[^}]*"version_number" *: *"\([^"]*\)".*/\1/p'
}

declare -A fetched=()
get_package() { # namespace, name, version → unpacked in $work/$name; then its dependencies
  local ns=$1 name=$2 version=$3 dep rest
  [[ -z ${fetched[$name]:-} ]] || return 0
  fetched[$name]=$version
  say "Downloading $ns/$name $version"
  fetch "https://thunderstore.io/package/download/$ns/$name/$version/" "$work/$name.zip"
  extract "$work/$name.zip" "$work/$name"
  [[ -f $work/$name/manifest.json ]] || die "$name $version: unexpected package layout (no manifest.json)"
  while IFS= read -r dep || [[ -n $dep ]]; do
    [[ -n $dep ]] || continue
    rest=${dep%-*} # Namespace-Name-1.2.3
    get_package "${rest%%-*}" "${rest#*-}" "${dep##*-}"
  done < <(tr -d '\n' <"$work/$name/manifest.json" | sed -n 's/.*"dependencies" *: *\[\([^]]*\)\].*/\1/p' | tr ',' '\n' | sed -n 's/.*"\([^"]*\)".*/\1/p')
}

# --- loader ------------------------------------------------------------------------------------------------------------------

enable_loader() {
  local ini=$resonite/hookfxr.ini
  # The bootstrap greps the whole file for enable=false, comments included, so every occurrence has to go. \r: the file ships with CRLF.
  sed 's/enable *= *\(false\|true\)/enable=true/I; s/^\([[:space:]]*target_assembly=\)[^\r]*/\1BepisLoader.dll/' "$ini" >"$work/ini"
  grep -q '^enable=true' "$work/ini" || printf 'enable=true\r\n' >>"$work/ini"
  grep -q '^[[:space:]]*target_assembly=' "$work/ini" || printf 'target_assembly=BepisLoader.dll\r\n' >>"$work/ini"
  if ! cmp -s "$work/ini" "$ini"; then cp "$ini" "$ini.bak"; cat "$work/ini" >"$ini"; say "Switched hookfxr on (previous settings in hookfxr.ini.bak)"; fi
}

install_bootstrap() { # source file
  local target=$resonite/LinuxBootstrap.sh
  if [[ -f $target ]] && ! grep -q BepisLoader "$target"; then cp "$target" "$target.stock"; say "Kept Resonite's own bootstrap as LinuxBootstrap.sh.stock"; fi
  tr -d '\r' <"$1" >"$work/bootstrap"
  cat "$work/bootstrap" >"$target"
  chmod +x "$target" 2>/dev/null || true # no-op on some ntfs mounts; Resonite runs it through sh
}

install_loader() {
  local version pack name dir
  version=$(latest_version ResoniteModding BepisLoader) || die "can't reach Thunderstore"
  [[ -n $version ]] || die "Thunderstore's answer has no BepisLoader version"
  get_package ResoniteModding BepisLoader "$version"
  pack=$work/BepisLoader/BepInExPack
  [[ -f $pack/BepisLoader.dll && -f $pack/LinuxBootstrap.sh && -d $pack/BepInEx/core ]] || die "BepisLoader $version: unexpected package layout"

  say "Installing BepisLoader $version"
  cp "$pack/LinuxBootstrap.sh" "$work/bootstrap.src"
  # Keep the user's hookfxr settings; everything else in the pack belongs to the loader.
  if [[ -f $resonite/hookfxr.ini ]]; then rm "$pack/hookfxr.ini"; fi
  rm "$pack/LinuxBootstrap.sh"
  rm -rf "$resonite/BepInEx/core"
  cp -R "$pack/." "$resonite/"
  install_bootstrap "$work/bootstrap.src"
  enable_loader

  for name in "${!fetched[@]}"; do
    [[ $name != BepisLoader ]] || continue
    say "Installing $name ${fetched[$name]}"
    for dir in plugins patchers; do
      if [[ -d $work/$name/$dir ]]; then mkdir -p "$resonite/BepInEx/$dir"; cp -R "$work/$name/$dir/." "$resonite/BepInEx/$dir/"; fi
    done
  done
}

repair() {
  [[ -f $resonite/BepisLoader.dll && -f $resonite/hookfxr.ini ]] || die "BepisLoader isn't installed; run without --repair"
  if grep -q BepisLoader "$resonite/LinuxBootstrap.sh" 2>/dev/null; then say "LinuxBootstrap.sh is already the loader's"
  else
    # Only the script is replaced; the installed loader stays.
    local version; version=$(latest_version ResoniteModding BepisLoader) || die "can't reach Thunderstore"
    [[ -n $version ]] || die "Thunderstore's answer has no BepisLoader version"
    get_package ResoniteModding BepisLoader "$version"
    install_bootstrap "$work/BepisLoader/BepInExPack/LinuxBootstrap.sh"
    say "Replaced LinuxBootstrap.sh"
  fi
  enable_loader
}

# --- build -------------------------------------------------------------------------------------------------------------------

has_sdk11() { "$1" --list-sdks 2>/dev/null | grep -q '^11\.'; }

find_sdk() {
  dotnet=$(command -v dotnet || true)
  if [[ -n $dotnet ]] && has_sdk11 "$dotnet"; then return; fi
  dotnet=$data/dotnet/dotnet
  if [[ -x $dotnet ]] && has_sdk11 "$dotnet"; then return; fi
  say "No .NET 11 SDK found; installing a private one in $data/dotnet"
  fetch https://dot.net/v1/dotnet-install.sh "$work/dotnet-install.sh"
  bash "$work/dotnet-install.sh" --channel 11.0 --install-dir "$data/dotnet" --no-path >"$work/dotnet.log" 2>&1 || { tail -20 "$work/dotnet.log" >&2; die ".NET 11 SDK install failed"; }
  has_sdk11 "$dotnet" || die "the .NET 11 SDK in $data/dotnet doesn't run"
}

# Up to 2026-12-30 the mod's ID started with jfmherokiller; the settings file is named after it.
keep_settings() {
  local old=$resonite/BepInEx/config/jfmherokiller.$mod.cfg new=$resonite/BepInEx/config/NoahGooder.$mod.cfg
  if [[ -f $old && ! -e $new ]]; then mv "$old" "$new"; say "Settings kept: ${new##*/}"; fi
}

build_mod() {
  local dotnet; find_sdk
  say "Building the mod with $dotnet"
  if [[ $dotnet == "$data"/* ]]; then export DOTNET_ROOT=$data/dotnet; fi # not a system install's root
  DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 "$dotnet" build "$repo/src/SourceImporter.Mod" -c Release -v q -p:Deploy=true "-p:ResonitePath=$resonite" || die "build failed (output above)"
}

# --- result ------------------------------------------------------------------------------------------------------------------

check() {
  say "Checking the install"
  local f
  for f in BepisLoader.dll BepInEx/core/BepInEx.Core.dll BepInEx/core/0Harmony.dll BepInEx/plugins/BepInExResoniteShim/BepInExResoniteShim.dll \
           "BepInEx/plugins/$mod/$mod.dll" "BepInEx/plugins/$mod/pipeline/SourceImport.dll" "BepInEx/plugins/$mod/pipeline/SourceImport.deps.json"; do
    if [[ -f $resonite/$f ]]; then ok "$f"; else bad "$f is missing"; fi
  done
  if grep -q BepisLoader "$resonite/LinuxBootstrap.sh" 2>/dev/null; then ok "LinuxBootstrap.sh starts the loader"; else bad "LinuxBootstrap.sh is Resonite's own (run with --repair)"; fi
  if grep -q '^enable=true' "$resonite/hookfxr.ini" 2>/dev/null && ! grep -q 'enable=false' "$resonite/hookfxr.ini"; then ok "hookfxr is enabled"; else bad "hookfxr is disabled (run with --repair)"; fi
  if [[ $action == check ]]; then
    local log=$resonite/BepInEx/LogOutput.log
    if [[ -f $log ]]; then say "Last run ($(date -r "$log" '+%F %T'))"; grep -iE "$mod|\[(Error|Fatal)" "$log" | tail -20 || echo "  the log doesn't mention $mod"
    else echo "  no BepInEx/LogOutput.log yet: Resonite hasn't started with the loader"; fi
  fi
  ((problems == 0)) || die "$problems problem(s)"
}

case $action in
  install)
    command -v curl >/dev/null || die "curl is required"
    install_loader
    build_mod
    keep_settings
    check
    cat <<EOF

Done. Start Resonite from Steam and drop a .mdl or .bsp into a world.
  Settings (after the first start): $resonite/BepInEx/config/NoahGooder.$mod.cfg
  If nothing happens:               scripts/install-mod.sh --check
  After a Resonite update:          scripts/install-mod.sh --repair
EOF
    ;;
  repair) command -v curl >/dev/null || die "curl is required"; repair; check ;;
  check) check ;;
  uninstall)
    if [[ -d $plugins/$mod ]]; then rm -rf "${plugins:?}/$mod"; say "Removed $mod (BepisLoader and other mods stay)"; else say "$mod isn't installed"; fi ;;
esac
