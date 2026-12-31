#!/usr/bin/env bash
# Builds the mod and packs it as a Thunderstore zip in dist/. Uploading is up to you. Needs the .NET 11 SDK and python3.
# Extra arguments go to the build.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build src/SourceImporter.Mod -c Release --nologo -v q "$@"
python3 - <<'PY'
import json, pathlib, re, struct, zipfile
plugin = pathlib.Path("src/SourceImporter.Mod/bin/plugin/ResoniteSourceImporter")
version = re.search(r"<Version>([\d.]+)</Version>", pathlib.Path("src/SourceImporter.Mod/SourceImporter.Mod.csproj").read_text())[1]
manifest = {
    "name": "ResoniteSourceImporter", "version_number": version, "website_url": "https://github.com/jfmherokiller/ResoniteSourceTools",
    "description": "Drag and drop Source engine maps, models and VPK addons into Resonite.",
    # The loader doesn't pull in the shim by itself, and the mod can't load without it.
    "dependencies": ["ResoniteModding-BepisLoader-1.8.0", "ResoniteModding-BepInExResoniteShim-0.10.0"],
}
assert f"## {version}" in pathlib.Path("packaging/CHANGELOG.md").read_text(), f"packaging/CHANGELOG.md has nothing about {version}"
icon = pathlib.Path("packaging/icon.png").read_bytes()
assert struct.unpack(">II", icon[16:24]) == (256, 256), "Thunderstore wants a 256x256 icon"
assert len(manifest["description"]) <= 250 and (plugin / "pipeline/SourceImport.dll").exists()
out = pathlib.Path("dist") / f"ResoniteSourceImporter-{version}.zip"
out.parent.mkdir(exist_ok=True)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("manifest.json", json.dumps(manifest, indent=2))
    z.writestr("icon.png", icon)
    z.write("packaging/README.md", "README.md")
    z.write("packaging/CHANGELOG.md", "CHANGELOG.md")
    z.write("packaging/THIRD-PARTY-NOTICES.txt", "THIRD-PARTY-NOTICES.txt")
    if pathlib.Path("LICENSE").exists(): z.write("LICENSE", "LICENSE")
    for f in sorted(plugin.rglob("*")):
        if f.is_file(): z.write(f, f"plugins/ResoniteSourceImporter/{f.relative_to(plugin).as_posix()}")
print(f"{out} ({out.stat().st_size / 1048576:.1f} MB)")
PY
