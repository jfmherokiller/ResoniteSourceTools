using Elements.Core;
using FrooxEngine;
using Renderite.Shared;
using Mirror = FrooxEngine.CameraPortal; // the renderer has a CameraPortal of its own

namespace SourceImporter.Mod;

/// <summary>SourceGltf.WaterMirror as JSON. Places are in Source units.</summary>
sealed record WaterMirror(string? Node, string Mirror, float[] At, float[] Normal, float[] Areas, float[] Tint, float Strength, float Ripple, bool Water);

/// <summary>
/// Water, polished floors and mirrors that show the world: Resonite's own CameraPortal and ReflectionMaterial, so guests see it without the mod. A mirror draws the scene once
/// more for everyone who has it in view, so only the one nearest to somebody works, as in the games. The rest keeps its plain look.
/// </summary>
static class Waters
{
    /// <summary>Meters at which a mirror goes off: water is seen from afar, floors and mirrors only from their room.</summary>
    static float Reach(WaterMirror w) => w.Water ? 120 : 25;

    static string Called(WaterMirror w) => $"{(w.Water ? "water" : MathF.Abs(w.Normal[2]) > 0.7f ? "floor" : "mirror")} at {w.At[0]:0} {w.At[1]:0} {w.At[2]:0}";

    public static void Setup(Slot map, string name, WaterMirror[] waters, int size)
    {
        if (waters.Length == 0) return;
        var nodes = new Dictionary<string, Slot>();
        foreach (var s in map.GetAllChildren()) if (s.Name is { } n && (n.StartsWith("source water ", StringComparison.Ordinal) || n.StartsWith("source mirror ", StringComparison.Ordinal))) nodes.TryAdd(n, s);
        var ready = new List<(WaterMirror Water, Slot Slot)>();
        foreach (var w in waters)
        {
            // The mirror has to come right after the surface, and both before glass and smoke. The surface hides what is painted on the ground below it.
            if (w.Node is not null && nodes.TryGetValue(w.Node, out var plain))
                foreach (var r in plain.GetComponentsInChildren<MeshRenderer>())
                    foreach (var m in r.Materials)
                        if (m is UnlitMaterial u) (u.RenderQueue.Value, u.ZWrite.Value) = (2900, ZWrite.On);
            // The importer may put the mesh on a slot of its own below the node.
            if (!nodes.TryGetValue(w.Mirror, out var node) || node.GetComponentsInChildren<MeshRenderer>().FirstOrDefault() is not { } renderer || renderer.Materials.Count == 0
                || MapLogicRunner.Place(map, w.At) is not { } level || MapLogicRunner.Place(map, [.. w.At.Zip(w.Normal, (p, n) => p + 100 * n)]) is not { } above) { Plugin.Log.LogWarning($"{name}: CHECK: the importer dropped '{w.Mirror}', so there's no reflection on the {Called(w)}"); continue; }
            var (slot, up) = (renderer.Slot, (above - level).Normalized);

            var picture = slot.AttachComponent<RenderTextureProvider>();
            picture.Size.Value = new int2(size, size);
            var material = slot.AttachComponent<ReflectionMaterial>();
            material.ReflectionTexture.Target = picture;
            // It comes as an ordinary texture: the import for baked light makes plain materials and drops normal maps.
            var ripples = renderer.Materials[0] switch { UnlitMaterial u => u.Texture.Target, PBS_Material p => p.AlbedoTexture.Target, _ => null };
            if (ripples is not null)
            {
                if (ripples is StaticTexture2D texture) texture.IsNormalMap.Value = true;
                material.NormalMap.Target = ripples;
                // The game bends the picture by a part of its height wherever the water is; here the bend shrinks with distance, so it's right at some 12 m (6 left the lake of INFRA's reserve nearly still).
                // Floors are nearer.
                material.Distort.Value = MathX.Clamp(w.Ripple * (w.Water ? 12 : 3), 0, 0.8f);
                if (w.Water)
                {
                    var drift = slot.AttachComponent<Panner2D>();
                    drift.Speed = new float2(0.02f, 0.035f);
                    drift.Target = material.NormalMapOffset;
                }
            }
            material.TintColor.Value = new colorX(w.Tint[0], w.Tint[1], w.Tint[2], w.Strength);
            material.BlendMode.Value = BlendMode.Alpha;
            material.Sidedness.Value = Sidedness.Front;
            material.ZWrite.Value = ZWrite.Off;
            (material.OffsetFactor.Value, material.OffsetUnits.Value) = (-2, -2);
            material.RenderQueue.Value = 2910;

            var portal = slot.AttachComponent<Mirror>();
            portal.RenderMode.Value = Mirror.Mode.Mirror;
            portal.PlaneNormal.Value = slot.GlobalDirectionToLocal(up).Normalized;
            portal.Renderer.Target = renderer;
            portal.ReflectionTexture.Target = picture;
            portal.DisableShadows.Value = true;
            renderer.Materials[0] = material;
            renderer.ShadowCastMode.Value = ShadowCastMode.Off;
            node.ActiveSelf = false;
            ready.Add((w, node));

            var off = MathX.Dot(slot.GlobalPosition - level, up);
            if (ripples is null && w.Ripple > 0) Plugin.Log.LogWarning($"{name}: CHECK: no ripples on the {Called(w)}: its texture didn't come with the import ({renderer.Materials[0]?.GetType().Name})");
            Plugin.Log.LogInfo($"{name}: {Called(w)}: mirror {size}x{size}, strength {w.Strength:0.00}, ripples {(ripples is null ? "none" : material.Distort.Value.ToString("0.00"))}, {w.Areas.Length / 6} areas");
            if (MathF.Abs(off) > 0.02f) Plugin.Log.LogWarning($"{name}: CHECK: the mirror of the {Called(w)} sits {off:0.00} m off its surface, so the picture will be shifted");
        }
        if (ready.Count > 0) Follow(map, name, ready);
    }

    /// <summary>Twice a second: the mirror nearest to each user, of those they are in front of, is on.</summary>
    static void Follow(Slot map, string name, List<(WaterMirror Water, Slot Slot)> waters)
    {
        Step();

        void Step()
        {
            if (map.IsRemoved || map.World.IsDestroyed) return;
            var wanted = new HashSet<Slot>();
            foreach (var u in map.World.AllUsers)
            {
                if (u.Root is not { } body || MapLogicRunner.ToSource(map, body.HeadPosition) is not { } eye) continue;
                var (best, nearest) = (float.MaxValue, (Slot?)null);
                foreach (var (water, slot) in waters)
                {
                    if (slot.IsRemoved || Enumerable.Range(0, 3).Sum(i => (eye[i] - water.At[i]) * water.Normal[i]) <= 0) continue;
                    var far = Distance(water, eye);
                    if (far < best && far * MapLogicRunner.MetersPerUnit < Reach(water)) (best, nearest) = (far, slot);
                }
                if (nearest is not null) wanted.Add(nearest);
            }
            foreach (var (water, slot) in waters)
                if (!slot.IsRemoved && slot.ActiveSelf != wanted.Contains(slot))
                {
                    slot.ActiveSelf = !slot.ActiveSelf;
                    Plugin.Log.LogInfo($"{name}: mirror of the {Called(water)} {(slot.ActiveSelf ? "on" : "off")}");
                }
            map.RunInSeconds(0.5f, Step);
        }
    }

    static float Distance(WaterMirror water, float[] eye)
    {
        var best = float.MaxValue;
        for (var i = 0; i + 5 < water.Areas.Length; i += 6)
        {
            var sum = 0f;
            for (var k = 0; k < 3; k++) { var d = MathF.Max(0, MathF.Max(water.Areas[i + k] - eye[k], eye[k] - water.Areas[i + 3 + k])); sum += d * d; }
            best = MathF.Min(best, sum);
        }
        return MathF.Sqrt(best);
    }
}
