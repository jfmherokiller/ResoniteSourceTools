using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Ladder(float[] Mins, float[] Maxs, bool On);
    sealed record Climbing(int Player, bool On, float[]? Velocity);
    sealed record Walker(int Player, float[] View, float[] Facing, float[] Move, bool Jump);

    /// <summary>
    /// Two ways up. Hands: a box around each ladder with Resonite's own <see cref="LocomotionGrip"/>, for everyone in a headset. Walking into it, as in the games: the
    /// logic says how fast, and the importer's own character goes there without gravity. Everyone simulates their own character, so guests on a desktop can't.
    /// </summary>
    sealed class Ladders : IDisposable
    {
        readonly Slot map;
        readonly string name;
        readonly World world;
        readonly Axes axes;
        readonly List<Slot> grips = [];
        CharacterController? held;
        // CharacterController.MoveDirection is documented nowhere: how well it fits the way someone really goes, read as a direction in the world, or in their own space.
        float inWorld, inOwn;
        float3? was;
        bool told;

        public Ladders(Slot map, string name, World world, Axes axes, Ladder[] ladders)
        {
            (this.map, this.name, this.world, this.axes) = (map, name, world, axes);
            foreach (var l in ladders)
            {
                var slot = map.AddSlot("source ladder");
                float3 a = axes.Point(l.Mins), b = axes.Point(l.Maxs), size = b - a;
                slot.LocalPosition = (a + b) * 0.5f;
                var box = slot.AttachComponent<BoxCollider>();
                box.Size.Value = new float3(MathF.Abs(size.x), MathF.Abs(size.y), MathF.Abs(size.z));
                box.Type.Value = ColliderType.Static;
                box.CharacterCollider.Value = false;
                box.IgnoreRaycasts.Value = true;
                slot.AttachComponent<LocomotionGrip>();
                slot.ActiveSelf = l.On;
                grips.Add(slot);
            }
            if (ladders.Length > 0) Plugin.Log.LogInfo($"{name}: {ladders.Length} ladders");
        }

        public void Switch(int[][]? changes)
        {
            foreach (var c in changes ?? []) if (c[0] < grips.Count && !grips[c[0]].IsRemoved) grips[c[0]].ActiveSelf = c[1] != 0;
        }

        /// <summary>The importer, as long as they walk: not while flying, or hanging on by hand.</summary>
        public Walker[] Walkers()
        {
            if (grips.Count == 0 || world.LocalUser is not { Root: { } root } user) return [];
            if (root.GetRegisteredComponent<LocomotionController>()?.ActiveModule is not PhysicalLocomotion { CharacterController: { } character } walk || walk.Mode.Value != PhysicalLocomotion.MovementMode.GroundTraction
                || walk.UsingGrip(Chirality.Left) || walk.UsingGrip(Chirality.Right)) { was = null; return []; }
            var move = character.MoveDirection;
            var own = root.Slot.LocalDirectionToGlobal(move) * move.Magnitude;
            var feet = root.GroundProjectedHeadPosition;
            if (held is null && move.Magnitude > 0.3f && was is { } before && feet - before is var went && went.Magnitude is > 0.002f and < 0.5f)
            {
                inWorld = inWorld * 0.98f + MathX.Dot(went.Normalized, move.Normalized);
                inOwn = inOwn * 0.98f + MathX.Dot(went.Normalized, own.Normalized);
            }
            was = feet;
            if (inOwn > inWorld + 0.5f) move = own;
            return [new(user.AllocationID, Direction(root.HeadRotation * float3.Forward), Direction(root.HeadFacingDirection), Direction(move), character.Jump)];
        }

        // Keeps its length.
        float[] Direction(float3 v)
        {
            var d = map.GlobalDirectionToLocal(v).Normalized * v.Magnitude;
            return v.Magnitude < 1e-4f ? [0, 0, 0] : [MathX.Dot(d, axes.X), MathX.Dot(d, axes.Y), MathX.Dot(d, axes.Z)];
        }

        public void Apply(Climbing[]? climbs)
        {
            foreach (var c in climbs ?? [])
            {
                if (world.LocalUser is not { Root: { } root } user || user.AllocationID != c.Player) continue;
                var character = held ?? (root.GetRegisteredComponent<LocomotionController>()?.ActiveModule as PhysicalLocomotion)?.CharacterController;
                if (character is null || character.IsRemoved) { held = null; continue; }
                if (c.On)
                {
                    if (!told)
                    {
                        told = true;
                        Plugin.Log.LogInfo($"{name}: first ladder; walking {character.MoveDirection} fits the world's axes {inWorld:0.0}, their own {inOwn:0.0}; gravity {character.ActualGravity}");
                    }
                    held = character;
                    character.OverrideGravity = float3.Zero;
                }
                else Release();
                // The logic counts in units of the map, which may have been scaled.
                if (c.Velocity is { } v) character.LinearVelocity = map.LocalVectorToGlobal(axes.Vector(v));
                else if (c.On) character.LinearVelocity = float3.Zero;
            }
        }

        void Release()
        {
            if (held is { IsRemoved: false }) held.OverrideGravity = null;
            held = null;
        }

        public void Dispose() => Release();
    }
}
