using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    /// <summary>
    /// player_speedmod: how fast this user walks. The character's own numbers are changed and put back: whenever somebody else sets one (Resonite does, from the user's settings), that counts as
    /// the new usual speed. Flying isn't touched, so there is always a way on.
    /// </summary>
    sealed class Pace(string name, World world) : IDisposable
    {
        const float Least = 0.15f; // maps stop players altogether for a scene and may never let them go again

        sealed class Kept { public required Sync<float> Field; public float Usual, Set; }

        readonly List<Kept> kept = [];
        CharacterController? character;
        float factor = 1;
        bool held;
        bool failed;

        public void Apply(float[][]? speeds)
        {
            foreach (var s in speeds ?? [])
                if ((int)s[0] == world.LocalUser.AllocationID && Plugin.Settings.WalkingSpeed.Value)
                {
                    factor = s[1] == 1 ? 1 : Math.Clamp(s[1], Least, 4);
                    Plugin.Log.LogInfo($"{name}: you walk at {factor:0.##} times the usual speed");
                }
        }

        /// <summary>A camera has their view (<see cref="Views"/>): they'd walk blindly.</summary>
        public void Hold(bool on) => held = on;

        public void Update()
        {
            if (failed) return;
            try
            {
                var factor = held ? 0 : this.factor;
                var now = factor == 1 ? null : (world.LocalUser.Root?.GetRegisteredComponent<LocomotionController>()?.ActiveModule as PhysicalLocomotion)?.CharacterController;
                if (!ReferenceEquals(now, character)) { Release(); character = now; if (now is not null) kept.AddRange(new[] { now.Speed, now.SlidingSpeed, now.AirSpeed }.Where(f => !f.IsDriven).Select(f => new Kept { Field = f, Usual = f.Value, Set = float.NaN })); }
                foreach (var k in kept)
                {
                    if (k.Field.Value != k.Set) k.Usual = k.Field.Value;
                    if (k.Usual * factor is var wanted && k.Field.Value != wanted) k.Field.Value = wanted;
                    k.Set = k.Field.Value;
                }
            }
            catch (Exception e)
            {
                failed = true;
                Plugin.Log.LogWarning($"{name}: CHECK: the walking speed can't be changed: {e}");
                Release();
            }
        }

        void Release()
        {
            if (character is { IsRemoved: false }) foreach (var k in kept) if (k.Field.Value == k.Set) k.Field.Value = k.Usual;
            kept.Clear();
            character = null;
        }

        public void Dispose() { try { Release(); } catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: the walking speed wasn't put back: {e.Message}"); } }
    }
}
