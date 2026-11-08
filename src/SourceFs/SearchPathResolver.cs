using System.Text.RegularExpressions;
using ValveKeyValue;

namespace SourceFs;

/// <summary>Expands gameinfo search paths into mounts, following the engine rules each branch uses.</summary>
public static class SearchPathResolver
{
    /// <param name="baseDirectory">Folder holding the game exe (hl2.exe, portal2.exe...); search paths are relative to it.</param>
    /// <param name="profile">From <see cref="GameProfiles.Resolve"/>; null detects it from the gameinfo.</param>
    /// <param name="options">Language and addon choices; null uses <see cref="MountOptions.Default"/>.</param>
    public static MountedFileSystem Mount(GameInfo info, string baseDirectory, GameProfile? profile = null, MountOptions? options = null)
        => new Builder(profile ?? GameProfiles.Detect(info), options ?? MountOptions.Default).Build(info, baseDirectory);

    sealed class Builder(GameProfile profile, MountOptions options)
    {
        readonly MountedFileSystem fs = new();
        // Keyed by the dir or _dir.vpk a provider reads: "|gameinfo_path|." and "infra" name the same dir, Revolution lists
        // pak01_dir.vpk that the Modern dir rule already mounts, and every content dir re-adds update/ and the DLC dirs.
        // The engine skips a path it already has (CBaseFileSystem::AddSearchPathInternal), so the first position wins.
        readonly Dictionary<string, IFileProvider> mounted = new(StringComparer.OrdinalIgnoreCase);
        readonly List<(string Path, bool Vpk, IReadOnlyList<string> Ids, string Origin)> pending = [];
        readonly bool modern = profile.Dialect == GameInfoDialect.Modern;
        // L4D/AS/Portal 2 branch: every VPK is searched before any loose dir (VDC Gameinfo.txt, "VPKs first, then directories").
        readonly bool vpksFirst = profile.Dialect == GameInfoDialect.Modern && profile.Branch == EngineBranch.Portal2;

        public MountedFileSystem Build(GameInfo info, string baseDir)
        {
            foreach (var entry in info.SearchPaths)
            {
                if (entry.PathIds.Contains("gamebin")) continue;
                foreach (var target in Expand(entry.RawValue, info.GameInfoDirectory, baseDir))
                    foreach (var path in LanguageFirst(target, entry.PathIds))
                        AddSearchPath(path, entry.PathIds, entry.RawValue);
            }
            if (profile.Implicit.HasFlag(ImplicitMounts.Addons) && options.Addons) AddAddons(info.GameInfoDirectory);
            foreach (var p in vpksFirst ? pending.Where(p => p.Vpk).Concat(pending.Where(p => !p.Vpk)) : pending)
                Commit(p.Path, p.Vpk, p.Ids, p.Origin);
            return fs;
        }

        // Modern (filesystem_init.cpp, portal2/l4d2): each "game" dir gets <dir>_<language> just above it.
        // Sdk2013 (filesystem_init.cpp, sdk2013): a path containing "_english" gets its _<language> copy above it.
        IEnumerable<string> LanguageFirst(string target, IReadOnlyList<string> ids)
        {
            var lang = options.Language.Trim().ToLowerInvariant();
            if (lang.Length > 0 && lang != "english")
            {
                if (modern && ids.Contains("game") && !IsVpk(target)) yield return Path.TrimEndingDirectorySeparator(target) + "_" + lang;
                else if (!modern && target.Contains("_english", StringComparison.Ordinal)) yield return target.Replace("_english", "_" + lang);
            }
            yield return target;
        }

        // CBaseFileSystem::AddSearchPath in Portal 2/INFRA filesystem_stdio.dll: for a GAME/MOD/PLATFORM path whose name holds
        // the content name, mount ../update, then (GAME/MOD only) ../<content>_dlcN..1, each with its pakNN, then the path itself.
        void AddSearchPath(string path, IReadOnlyList<string> ids, string origin)
        {
            if (IsVpk(path)) { AddVpk(path, ids, origin); return; }
            var dir = Path.TrimEndingDirectorySeparator(path);
            var name = Path.GetFileName(dir);
            // The engine matches the content name anywhere in the path (stristr); the dir name avoids hits from the library path.
            if (modern && profile.ContentName is { } content && (profile.Implicit & (ImplicitMounts.Update | ImplicitMounts.Dlc)) != 0
                && ids.Any(i => i is "game" or "mod" or "platform")
                && name.StartsWith(content, StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(dir) is { } parent)
            {
                if (profile.Implicit.HasFlag(ImplicitMounts.Update))
                    AddDir(Path.Combine(parent, "update"), ids, $"{origin} (implicit update)");
                if (profile.Implicit.HasFlag(ImplicitMounts.Dlc) && ids.Any(i => i is "game" or "mod"))
                {
                    // A language dir (portal2_french) probes portal2_dlcN_french on Portal 2; INFRA has no such variant.
                    var lang = profile.Implicit.HasFlag(ImplicitMounts.LanguageDlc) && name.Length > content.Length + 1 && name[content.Length] == '_'
                        ? name[(content.Length + 1)..] : null;
                    foreach (var dlc in DlcDirs(parent, content, lang))
                        AddDir(dlc, ids, $"{origin} (implicit {Path.GetFileName(dlc)})");
                }
            }
            AddDir(dir, ids, origin);
        }

        // Probes dlc1..99 and stops at the first missing dir or one holding dlc_disabled.txt; the highest DLC mounts first.
        static List<string> DlcDirs(string parent, string content, string? lang)
        {
            var found = new List<string>();
            for (var n = 1; n < 100; n++)
            {
                var dir = Path.Combine(parent, lang is null ? $"{content}_dlc{n}" : $"{content}_dlc{n}_{lang}");
                if (!Directory.Exists(dir) || File.Exists(Path.Combine(dir, "dlc_disabled.txt"))) break;
                found.Add(dir);
            }
            found.Reverse();
            return found;
        }

        void AddDir(string dir, IReadOnlyList<string> ids, string origin)
        {
            if (!Directory.Exists(dir)) return;
            if (modern)
            {
                // A Modern dir mounts pak01_dir.vpk, pak02_dir.vpk... up to the first gap (INFRA keeps its maps in pak02).
                for (var n = 1; n < 99; n++)
                {
                    var pak = Path.Combine(dir, $"pak{n:00}_dir.vpk");
                    if (!File.Exists(pak)) break;
                    pending.Add((pak, true, ids, $"{origin} + {Path.GetFileName(pak)}"));
                }
            }
            pending.Add((dir, false, ids, origin));
        }

        void AddVpk(string target, IReadOnlyList<string> ids, string origin)
        {
            // "hl2_textures.vpk" refers to hl2_textures_dir.vpk + numbered archives.
            var dirVpk = target.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? target : target[..^4] + "_dir.vpk";
            var path = File.Exists(dirVpk) ? dirVpk : File.Exists(target) ? target : null;
            if (path is not null) pending.Add((path, true, ids, origin));
        }

        // L4D2 engine.dll (FileSystem_UpdateAddonSearchPaths): addons/*.vpk, then addons/workshop/*.vpk, above all game content.
        // addonlist.txt ("AddonList" { "workshop\123.vpk" "0" }) turns off entries set to 0; unlisted addons load.
        void AddAddons(string modDir)
        {
            var addons = Path.Combine(modDir, "addons");
            if (!Directory.Exists(addons)) return;
            var disabled = ReadDisabledAddons(Path.Combine(modDir, "addonlist.txt"));
            var workshop = Path.Combine(addons, "workshop");
            var vpks = Directory.EnumerateFiles(addons, "*.vpk").Order(StringComparer.OrdinalIgnoreCase)
                .Concat(Directory.Exists(workshop) ? Directory.EnumerateFiles(workshop, "*.vpk").Order(StringComparer.OrdinalIgnoreCase) : [])
                .Where(v => !IsVpkArchive(v) && !disabled.Contains(Path.GetRelativePath(addons, v).Replace('\\', '/')));
            var at = 0;
            foreach (var vpk in vpks) pending.Insert(at++, (vpk, true, ["game"], $"addons (implicit {Path.GetRelativePath(addons, vpk)})"));
        }

        static HashSet<string> ReadDisabledAddons(string file)
        {
            var off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(file)) return off;
            using var s = File.OpenRead(file);
            var root = (KVObject)KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(s);
            foreach (var (key, value) in root.Children)
                if (key is not null && value.ToString()?.Trim() == "0") off.Add(key.Replace('\\', '/'));
            return off;
        }

        void Commit(string path, bool vpk, IReadOnlyList<string> ids, string origin)
        {
            var key = Path.TrimEndingDirectorySeparator(path);
            if (mounted.TryGetValue(key, out var existing)) { fs.AddPathIds(existing, ids); return; }
            IFileProvider provider = vpk ? new VpkProvider(path) : new LooseDirectoryProvider(path);
            mounted[key] = provider;
            fs.Add(provider, ids, origin);
        }
    }

    static IEnumerable<string> Expand(string raw, string gameInfoDir, string baseDir)
    {
        var v = raw.Replace('\\', '/');
        string root;
        if (v.StartsWith("|gameinfo_path|", StringComparison.OrdinalIgnoreCase)) { root = gameInfoDir; v = v["|gameinfo_path|".Length..]; }
        // SDK 2013: "all source engine paths" = the base dir plus mounted app dirs; the base dir covers local installs.
        else if (v.StartsWith("|all_source_engine_paths|", StringComparison.OrdinalIgnoreCase)) { root = baseDir; v = v["|all_source_engine_paths|".Length..]; }
        else root = baseDir;

        var full = Path.GetFullPath(Path.Combine(root, v.TrimStart('/')));
        if (v.EndsWith("/*"))
        {
            // custom/*: every subfolder and VPK, alphabetical. Numbered archives (x_000.vpk) belong to x_dir.vpk.
            var dir = full[..^2];
            if (!Directory.Exists(dir)) yield break;
            foreach (var e in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase))
                if (Directory.Exists(e) || (IsVpk(e) && !IsVpkArchive(e))) yield return e;
        }
        else yield return full;
    }

    static bool IsVpk(string path) => path.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase);

    static bool IsVpkArchive(string path) => Regex.IsMatch(Path.GetFileName(path), @"_\d{3}\.vpk$", RegexOptions.IgnoreCase);
}
