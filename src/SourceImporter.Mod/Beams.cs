using System.Diagnostics;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shape of SourceImport.MapLogic.Beam.
    sealed record Beam(int Id, float[] A, float[] B, float Width, float Noise, float[] Color, float For, bool On);

    /// <summary>
    /// Beams and lightning: two of Resonite's LightningMesh per beam, a bright core in a dim sleeve. One number makes them all flicker, so it's one small message
    /// however many there are, and guests see the same.
    /// </summary>
    sealed class Beams(Slot map, string name, Axes axes)
    {
        const double Flicker = 0.12;
        const int Segments = 24;

        sealed class Shown
        {
            public required Slot Slot;
            public required LightningMesh[] Meshes;
            public required UnlitMaterial[] Materials;
            public Beam? Last;
            public double Gone = double.PositiveInfinity;
        }

        readonly Dictionary<int, Shown> shown = [];
        readonly Stopwatch clock = Stopwatch.StartNew();
        Slot? home;
        ValueField<int>? seed;
        double next;
        bool told;

        double Now => clock.Elapsed.TotalSeconds;

        public void Apply(Beam b)
        {
            try
            {
                if (!b.On) { if (shown.Remove(b.Id, out var gone) && !gone.Slot.IsRemoved) gone.Slot.Destroy(); return; }
                if (map.IsRemoved) return;
                if (!shown.TryGetValue(b.Id, out var s) || s.Slot.IsRemoved) shown[b.Id] = s = Make();
                Set(s, b);
                if (b.For > 0) s.Gone = Now + b.For;
                if (!told) Plugin.Log.LogInfo($"{name}: first beam, {b.Width:0.#} wide, from {map.LocalPointToGlobal(axes.Point(b.A))} to {map.LocalPointToGlobal(axes.Point(b.B))}");
                told = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: a beam couldn't be made: {e}"); }
        }

        Shown Make()
        {
            if (home is null || home.IsRemoved)
            {
                home = map.AddSlot("source beams");
                home.PersistentSelf = false; // in a saved copy nothing would ever switch them off
                seed = home.AttachComponent<ValueField<int>>();
            }
            var slot = home.AddSlot("beam");
            var (meshes, materials) = (new LightningMesh[2], new UnlitMaterial[2]);
            for (var i = 0; i < 2; i++)
            {
                var mesh = meshes[i] = slot.AttachComponent<LightningMesh>();
                mesh.Seed.DriveFrom(seed!.Value);
                mesh.Points.Value = 6;
                mesh.Topology.Value = SegmentedBuilder.Topology.Circle;
                mesh.StrikeLevels.Clear();
                mesh.StrikeLevels.Add();
                mesh.StrikeLevels[0].ChildCount.Value = 0;
                var material = materials[i] = slot.AttachComponent<UnlitMaterial>();
                material.BlendMode.Value = BlendMode.Additive;
                material.Sidedness.Value = Sidedness.Front;
                material.ZWrite.Value = ZWrite.Off;
                var renderer = slot.AttachComponent<MeshRenderer>();
                renderer.Mesh.Target = mesh;
                renderer.Materials.Add(material);
                renderer.ShadowCastMode.Value = ShadowCastMode.Off;
            }
            return new() { Slot = slot, Meshes = meshes, Materials = materials };
        }

        void Set(Shown s, Beam b)
        {
            float3 a = axes.Point(b.A), z = axes.Point(b.B);
            for (var i = 0; i < 2; i++)
            {
                var mesh = s.Meshes[i];
                if (mesh.Point0.Value != a) mesh.Point0.Value = a;
                if (mesh.Point1.Value != z) mesh.Point1.Value = z;
                if (s.Last is { } last && last.Width == b.Width && last.Noise == b.Noise && last.Color.SequenceEqual(b.Color)) continue;
                var level = mesh.StrikeLevels[0];
                // Width is that of the texture, whose edges are dim.
                level.StartWidth.Value = level.EndWidth.Value = MathF.Max(b.Width, 0.5f) * MetersPerUnit * (i == 0 ? 0.3f : 0.8f);
                level.Segments.Value = b.Noise > 0 ? Segments : 1;
                level.MinOffset.Value = 0;
                level.MaxOffset.Value = b.Noise * MetersPerUnit;
                var bright = b.Color[3] * (i == 0 ? 1 : 0.3f);
                s.Materials[i].TintColor.Value = new colorX(b.Color[0], b.Color[1], b.Color[2], bright, ColorProfile.sRGB);
            }
            s.Last = b;
        }

        public void Update()
        {
            if (shown.Count == 0) return;
            foreach (var (id, s) in shown.Where(s => Now >= s.Value.Gone || s.Value.Slot.IsRemoved).ToList())
            {
                shown.Remove(id);
                if (!s.Slot.IsRemoved) s.Slot.Destroy();
            }
            if (Now < next || seed is not { IsRemoved: false } || shown.Values.All(s => s.Last?.Noise is not > 0)) return;
            next = Now + Flicker;
            seed.Value.Value++;
        }
    }
}
