#!/usr/bin/env bash
# Releases the mod: sets the version, writes the changelog, tags and pushes. GitHub then tests it, packs it and uploads it to Thunderstore.
#   scripts/release.sh 0.1.1 "Fixed lamp glows" "Source mods work"    one line in the changelog per note
#   scripts/release.sh 0.1.0                                           a version the changelog already has
#   scripts/release.sh --yes next "Fixed lamp glows"                    doesn't ask; "next" adds one to the last number (GitHub's button uses this)
# Uploads to Thunderstore can't be deleted, and a version can't be uploaded twice.
set -euo pipefail
cd "$(dirname "$0")/.."
case ${1:-} in ""|-h|--help) sed -n '2,6p' "$0" | sed 's/^# \?//'; exit 0;; esac
die() { echo "$*" >&2; exit 1; }
yes=; if [[ $1 == --yes ]]; then yes=1; shift; fi
csproj=src/SourceImporter.Mod/SourceImporter.Mod.csproj log=packaging/CHANGELOG.md
version=${1:-}; version=${version#v}; (($# == 0)) || shift
if [[ $version == next ]]; then
  last=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$csproj")
  version=${last%.*}.$((${last##*.} + 1))
fi
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "a version looks like 0.1.1"
[[ $(git branch --show-current) == main ]] || die "switch to main first"
[[ -z $(git status --porcelain --untracked-files=no) ]] || die "there are changes that aren't committed (git status)"
git fetch -q origin main --tags
[[ -z $(git rev-list HEAD..origin/main) ]] || die "GitHub is ahead: git pull first"
git rev-parse -q --verify "refs/tags/v$version" > /dev/null && die "v$version is released already"

if ! grep -qx "## $version" "$log"; then
  (($# > 0)) || die "say what's new: scripts/release.sh $version \"first change\" \"second change\""
  { echo "# Changelog"; echo; echo "## $version"; echo; printf -- '- %s\n' "$@"; tail -n +2 "$log"; } > "$log.new" && mv "$log.new" "$log"
elif (($# > 0)); then die "$log already has $version"; fi
sed -i "s:<Version>.*</Version>:<Version>$version</Version>:" "$csproj"

echo "Version $version:"; awk -v v="## $version" '$0 == v { on = 1; next } /^## / { on = 0 } on && NF' "$log"
[[ $yes ]] && answer=y || read -rp "Release this to GitHub and Thunderstore? [y/N] " answer || answer=n
if [[ $answer != [yY]* ]]; then git checkout -q -- "$csproj" "$log"; die "nothing released"; fi
git add "$csproj" "$log"
git diff --cached --quiet || git commit -qm "Release $version"
git tag -a "v$version" -m "Resonite Source Importer $version"
git push -q --atomic origin main "v$version"
echo "Tagged. Watch it: https://github.com/jfmherokiller/ResoniteSourceTools/actions"
