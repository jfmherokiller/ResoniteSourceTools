using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using AudioRolloffCurve = Awwdio.AudioRolloffCurve;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record SoundFile(string Name, float Seconds, bool Loops, string Stored);
    sealed record Sound(int Id, int File, int E, float[] At, float[] Map, float Volume, float Pitch, float Near, float Far, float Fade, bool Start, bool Stop, int[]? Hearers);

    /// <summary>
    /// Plays the map's sounds with stock AudioOutput and AudioClipPlayer components, so everyone hears them. A file is shared with the session when it first plays.
    /// </summary>
    sealed class Sounds(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots, string folder, SoundFile[] files)
    {
        sealed class Playing
        {
            public required Sound Sound;
            public required Slot Slot;
            public required AudioOutput Output;
            public required AudioClipPlayer Player;
            public bool Started, HearersChanged = true;
            public double Since, From, FadeStart, LastStep;
            public float Volume; // as last set
        }

        const float Everywhere = 1e6f, MaxWait = 10, FadeStep = 0.1f;

        readonly Dictionary<int, Playing> playing = [];
        readonly StaticAudioClip?[] clips = new StaticAudioClip?[files.Length];
        readonly bool[] asked = new bool[files.Length];
        readonly Axes? local = Axes.Local(map);
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Slot? home;
        int[] users = [];
        readonly HashSet<int> told = [];

        double Now => clock.Elapsed.TotalSeconds;

        public void Apply(Sound s)
        {
            if ((uint)s.File >= (uint)files.Length) return;
            if (s.Start) { Start(s); return; }
            if (!playing.TryGetValue(s.Id, out var p)) return; // over already
            if (s.Stop && (s.Fade <= 0 || !p.Started)) { End(p); return; }
            p.HearersChanged |= !(s.Hearers ?? []).SequenceEqual(p.Sound.Hearers ?? []);
            if (s.Pitch != p.Sound.Pitch) p.Player.Speed = s.Pitch;
            p.Sound = s;
            Fade(p);
        }

        void Fade(Playing p)
        {
            p.From = p.Volume;
            p.FadeStart = Now;
            if (p.Sound.Fade <= 0) p.Output.Volume.Value = p.Volume = p.Sound.Volume;
        }

        void Start(Sound s)
        {
            if (map.IsRemoved) return;
            Slot slot;
            if (s.E >= 0 && local is not null && slots.TryGetValue(s.E, out var rest) && !rest.Slot.IsRemoved)
            {
                slot = rest.Slot.AddSlot("source sound");
                slot.LocalPosition = local.Vector(s.At);
            }
            else
            {
                slot = map.AddSlot("source sound");
                slot.LocalPosition = axes.Point(s.Map);
            }
            slot.PersistentSelf = false; // in a saved copy nothing would ever stop it
            var output = slot.AttachComponent<AudioOutput>();
            var player = slot.AttachComponent<AudioClipPlayer>();
            output.Source.Target = player;
            output.RolloffMode.Value = AudioRolloffCurve.LogarithmicFadeOff;
            output.DistanceSpace.Value = AudioDistanceSpace.Local;
            output.DopplerLevel.Value = 0;
            if (s.Near > 0)
            {
                output.MinDistance.Value = s.Near * MetersPerUnit;
                output.MaxDistance.Value = s.Far * MetersPerUnit;
            }
            else
            {
                output.SpatialBlend.Value = 0;
                output.Spatialize.Value = false;
                output.MinDistance.Value = output.MaxDistance.Value = Everywhere;
            }
            output.Volume.Value = 0;
            player.Speed = s.Pitch;
            playing[s.Id] = new() { Sound = s, Slot = slot, Output = output, Player = player, Since = Now };
            Fetch(s.File);
        }

        void Fetch(int file)
        {
            if (asked[file]) return;
            asked[file] = true;
            map.StartGlobalTask(async () =>
            {
                try
                {
                    var db = map.Engine.LocalDB;
                    await default(ToBackground);
                    var url = await db.ImportLocalAssetAsync(Path.Combine(folder, files[file].Stored), LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    await default(ToWorld);
                    if (map.IsRemoved) return;
                    if (url is null) throw new FileNotFoundException("not imported");
                    home ??= map.AddSlot("source sounds");
                    var slot = home.AddSlot(files[file].Name);
                    var clip = slot.AttachComponent<StaticAudioClip>();
                    clip.URL.Value = url;
                    // Short ones stay in memory, so the next time there's no wait.
                    if (files[file].Seconds < 10) slot.AttachComponent<AssetLoader<AudioClip>>().Asset.Target = clip;
                    clips[file] = clip;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: sound '{files[file].Name}' couldn't be loaded: {e.Message}"); }
            });
        }

        void End(Playing p)
        {
            playing.Remove(p.Sound.Id);
            if (!p.Slot.IsRemoved) p.Slot.Destroy();
        }

        public void Update()
        {
            if (playing.Count == 0) return;
            var here = world.AllUsers.Select(u => (int)u.AllocationID).Order().ToArray();
            var joined = !here.SequenceEqual(users);
            users = here;
            foreach (var p in playing.Values.ToList())
            {
                if (p.Slot.IsRemoved || p.Output.IsRemoved || p.Player.IsRemoved) { playing.Remove(p.Sound.Id); continue; }
                var s = p.Sound;
                var file = files[s.File];
                if (p.HearersChanged || joined) Exclude(p);
                if (!p.Started)
                {
                    // Nothing loads until something refers to it: waiting first kept every file of 10 s and more silent (Black Mesa's tram announcer, 2026-12-30).
                    if (clips[s.File] is { } clip && p.Player.Clip.Target != clip) p.Player.Clip.Target = clip;
                    if (clips[s.File] is not { IsAssetAvailable: true })
                    {
                        if (Now - p.Since <= MaxWait || file.Loops) continue;
                        Plugin.Log.LogWarning($"{name}: '{file.Name}' didn't load in {MaxWait:F0} s, so it was skipped");
                        End(p);
                        continue;
                    }
                    p.Player.Loop = file.Loops;
                    p.Player.Play();
                    p.Started = true;
                    p.Since = Now;
                    Fade(p);
                    if (told.Add(s.File)) Plugin.Log.LogInfo($"{name}: first '{file.Name}', {(s.Near > 0 ? $"heard up to {s.Far * MetersPerUnit:F0} m away" : "heard everywhere")}, volume {s.Volume:0.##}");
                }
                else if (!file.Loops && Now - p.Since > file.Seconds / Math.Max(s.Pitch, 0.01f) + 1) { End(p); continue; }
                if (s.Fade <= 0 || p.Volume == s.Volume && !s.Stop) continue;
                var done = Math.Clamp((Now - p.FadeStart) / s.Fade, 0, 1);
                // Every step is network traffic.
                if (done < 1 && Now - p.LastStep < FadeStep) continue;
                p.LastStep = Now;
                p.Output.Volume.Value = p.Volume = (float)(p.From + (s.Volume - p.From) * done);
                if (done >= 1 && s.Stop) End(p);
            }
        }

        void Exclude(Playing p)
        {
            p.HearersChanged = false;
            if (p.Sound.Hearers is not { } hearers) return;
            foreach (var u in world.AllUsers)
            {
                var hears = hearers.Contains((int)u.AllocationID);
                if (hears == !p.Output.IsUserExluded(u)) continue;
                if (hears) p.Output.RemoveExludedUser(u); else p.Output.ExludeUser(u);
            }
        }
    }
}
