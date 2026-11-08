# User mount config (`mounts.cfg`)

Extra games or folders to mount **below** the host game's own search paths, in the spirit of GMod's `cfg/mount.cfg`.
`MountConfig.Load(path).Apply(fs, steamRoot)` mounts each entry; the CLI loads `--mounts <file>`, or the default file when it exists:
`%APPDATA%\ResoniteSourceTools\mounts.cfg` (Windows), `~/.config/ResoniteSourceTools/mounts.cfg` (Linux). `--no-mounts` skips it.

```
"mounts"
{
    // Listed first = searched first. All of these sit below the host game's content.
    "hl2"     { "appid" "220" }                    // installed app, found through Steam's libraryfolders.vdf + appmanifest
    "ep2"     "420"                                // shorthand: name -> AppId
    "custom"  { "appid" "12345" "dir" "mymod" }    // dir = content folder holding gameinfo.txt inside the install
    "portal"  { "appid" "400" "enabled" "0" }      // kept but off
    "cstrike" "C:\srcds\cstrike"                 // shorthand: name -> folder (GMod mount.cfg style)
    "loose"   { "path" "/srv/content" }
}
```

- **AppId entries** go through `SteamLibrary.FindApp(steamRoot, appId)` (`--steam-root`, else `SteamLibrary.DefaultSteamRoot()`:
  `C:\Program Files (x86)\Steam`, `~/.steam/steam`, `~/.local/share/Steam`). The content dir is `dir`, else the built-in
  `GameMounter.ContentDirs` table (220 `hl2`, 340 `lostcoast`, 380 `episodic`, 420 `ep2`, 440 `tf`...), else the first subfolder whose
  gameinfo `SteamAppId` matches. That gameinfo is resolved with **its own** profile (dialect, DLC dirs, VPK order), and only its `game`
  paths are kept: `mod`, write, `platform` and `gamebin` paths belong to the host.
- **Folder entries:** a folder with `gameinfo.txt` mounts like an app; any other folder mounts its `*_dir.vpk` files (alphabetical)
  and then the folder itself.
- Every mounted provider gets path IDs `game` and the entry name (GMod's `file.Find(path, "hl2")`). A dir or VPK the host already
  mounts keeps its position and only gains the name.
- Missing apps, missing folders, disabled entries and broken lines come back as `MountResult`s (`NotInstalled`, `NotFound`, `Disabled`,
  `Failed`) or `MountConfig.Warnings`. Nothing throws, and the CLI prints them to stderr as `mount <name>: <status>`.
- GMod's own files load too: `garrysmod/cfg/mount.cfg` (`"mountcfg"`: name -> folder) and `cfg/mountdepots.txt`
  (`"gamedepotsystem"`: content dir -> `0`/`1`, mapped to AppIds through `ContentDirs`; unknown names become warnings).
