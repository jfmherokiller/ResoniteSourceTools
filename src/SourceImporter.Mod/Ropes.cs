using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic.
    sealed record Rope(int Id, float[] A, float[] B, float Width, float[] Color, int On);
    sealed record RopeMove(int Id, float[] A, float[] B);

    /// <summary>Ropes tied to things that move: a SegmentMesh between their ends each. Those with both ends on one thing hang under its slot and need no more news.</summary>
    sealed class Ropes
    {
        readonly Slot map;
        readonly Axes axes;
        readonly Dictionary<int, SegmentMesh> meshes = [];

        public Ropes(Slot map, string name, Axes axes, Dictionary<int, Rest> slots, Rope[] ropes, Shades shades)
        {
            (this.map, this.axes) = (map, axes);
            if (ropes.Length == 0) return;
            var home = map.AddSlot("source ropes");
            foreach (var r in ropes)
            {
                var slot = (r.On >= 0 && slots.TryGetValue(r.On, out var carrier) ? carrier.Slot : home).AddSlot("source rope");
                var mesh = slot.AttachComponent<SegmentMesh>();
                // The slot may be scaled along with what it hangs on.
                mesh.Radius.Value = slot.GlobalScaleToLocal(map.LocalScaleToGlobal(r.Width / 2 * MetersPerUnit));
                Place(mesh, r.A, r.B);
                var material = slot.AttachComponent<UnlitMaterial>();
                shades.Add(material, new colorX(r.Color[0], r.Color[1], r.Color[2], 1, ColorProfile.Linear));
                var renderer = slot.AttachComponent<MeshRenderer>();
                renderer.Mesh.Target = mesh;
                renderer.Materials.Add(material);
                if (r.On < 0 || !slots.ContainsKey(r.On)) meshes[r.Id] = mesh;
            }
            Plugin.Log.LogInfo($"{name}: {ropes.Length} pieces of rope on things that move");
        }

        void Place(SegmentMesh mesh, float[] a, float[] b)
        {
            mesh.PointA.Value = mesh.Slot.GlobalPointToLocal(map.LocalPointToGlobal(axes.Point(a)));
            mesh.PointB.Value = mesh.Slot.GlobalPointToLocal(map.LocalPointToGlobal(axes.Point(b)));
        }

        public void Move(RopeMove m) { if (meshes.TryGetValue(m.Id, out var mesh) && !mesh.IsRemoved) Place(mesh, m.A, m.B); }
    }
}
