using System.Numerics;

namespace SourcePacks.Logic;

/// <summary>An input as the entity receives it: the converted value plus activator and caller (inputdata_t).</summary>
public readonly record struct InputData(IoValue Value, SimEntity? Activator, SimEntity? Caller);

/// <summary>
/// Runtime behaviour of one entity class in a <see cref="LogicWorld"/>, written to match the engine's server code so a test can run a map's
/// I/O and so the ProtoFlux compiler has an executable reference for what each input does. Handlers return one from
/// <see cref="EntityHandler.CreateLogic"/>. Common CBaseEntity inputs (Kill, AddOutput, FireUser1-4, Use) are handled by the world.
/// </summary>
public abstract class EntityLogic
{
    public SimEntity Self { get; internal set; } = null!;
    public LogicWorld World { get; internal set; } = null!;

    /// <summary>Called once for every entity after all of them exist (Spawn reads keyvalues).</summary>
    protected internal virtual void Spawn() { }
    /// <summary>Called after every entity spawned (CBaseEntity::Activate): look up other entities, start thinks.</summary>
    protected internal virtual void Activate() { }
    /// <summary>Handles an input already converted to its declared type; return false to let the world try the common inputs.</summary>
    protected internal virtual bool Input(string input, InputData data) => false;
    /// <summary>The Use input or a player +use (CBaseEntity::Use).</summary>
    protected internal virtual void Use(SimEntity? activator, SimEntity? caller) { }
    /// <summary>Something entered the entity's volume (only triggers care).</summary>
    protected internal virtual void StartTouch(SimEntity other) { }
    protected internal virtual void EndTouch(SimEntity other) { }
    /// <summary>A host stimulus without an input, e.g. "Look" for trigger_look or "Damage" for breakables.</summary>
    protected internal virtual void Signal(string signal, SimEntity? activator) { }
    protected internal virtual void OnRemove() { }

    /// <summary>Observable state for tests and the debugger (door position, relay enabled, counter value, ...).</summary>
    public virtual IReadOnlyDictionary<string, string> State => new Dictionary<string, string>();

    protected double Now => World.Time;
    protected void Fire(string output, SimEntity? activator, IoValue value = default) => World.FireOutput(Self, output, value, activator);
    protected void Fire(string output, SimEntity? activator, SimEntity? caller, IoValue value) => World.FireOutput(Self, output, value, activator, caller);
    /// <summary>SetNextThink on a named context; a new think replaces the pending one with the same context.</summary>
    protected void Think(double delay, Action action, string context = "") => World.Schedule(Self, delay, context, action);
    protected void CancelThink(string context = "") => World.CancelThink(Self, context);
    protected double? NextThink(string context = "") => World.NextThink(Self, context);
    protected void Effect(string name, string? detail = null) => World.Effect(Self, name, detail);
    protected void Remove() => World.Remove(Self);
    protected string? Key(string key) => Self.Get(key);
    protected float Float(string key, float fallback = 0) => Self.Float(key, fallback);
    protected int Int(string key, int fallback = 0) => Self.Int(key, fallback);
    protected bool Bool(string key) => Self.Int(key) != 0;
    protected bool Flag(int bit) => Self.HasSpawnFlag(bit);

    /// <summary>QAngle (pitch, yaw, roll in degrees) → forward vector (mathlib AngleVectors).</summary>
    public static Vector3 Forward(Vector3 angles)
    {
        var p = angles.X * MathF.PI / 180;
        var y = angles.Y * MathF.PI / 180;
        return new(MathF.Cos(p) * MathF.Cos(y), MathF.Cos(p) * MathF.Sin(y), -MathF.Sin(p));
    }
}

/// <summary>An entity whose model plays sequences. The host starts <see cref="Sequence"/> whenever <see cref="Plays"/> changes.</summary>
public interface IAnimatedLogic
{
    /// <summary>The sequence shown now; null = the model's first one, standing still.</summary>
    string? Sequence { get; }
    /// <summary>Counts starts, so playing the same sequence again shows.</summary>
    int Plays { get; }
    /// <summary>1 = normal, 0 = paused.</summary>
    float PlaybackRate { get; }
}

/// <summary>
/// One-dimensional constant-speed motion (CBaseToggle LinearMove/AngularMove along a fixed axis): position in units or degrees,
/// re-planned when the speed or destination changes, with an arrival callback at the exact time.
/// </summary>
public sealed class Mover(EntityLogic owner, LogicWorld world, double position, string context = "move")
{
    double start = position, startTime, velocity;

    public double Destination { get; private set; } = position;
    public double Speed { get; private set; }
    public bool Moving => velocity != 0;

    public double Position => Moving ? start + velocity * (world.Time - startTime) : start;

    /// <summary>Moves toward <paramref name="destination"/>; at the destination already, <paramref name="arrived"/> runs now (LinearMove's MoveDone).</summary>
    public void MoveTo(double destination, double speed, Action arrived)
    {
        var p = Position;
        start = p;
        startTime = world.Time;
        Destination = destination;
        Speed = Math.Abs(speed);
        var distance = destination - p;
        if (Math.Abs(distance) < 1e-6 || Speed <= 0)
        {
            velocity = 0;
            world.CancelThink(owner.Self, context);
            if (Math.Abs(distance) < 1e-6) { start = destination; arrived(); }
            return;
        }
        velocity = Math.Sign(distance) * Speed;
        world.Schedule(owner.Self, Math.Abs(distance) / Speed, context, () =>
        {
            start = destination;
            velocity = 0;
            arrived();
        });
    }

    /// <summary>Same destination at a new speed (InputSetSpeed during a move).</summary>
    public void SetSpeed(double speed, Action arrived)
    {
        if (Moving) MoveTo(Destination, speed, arrived);
        else Speed = Math.Abs(speed);
    }

    public void Stop()
    {
        start = Position;
        velocity = 0;
        Destination = start;
        world.CancelThink(owner.Self, context);
    }

    /// <summary>Puts the mover somewhere without moving (spawn position, SetPositionImmediately).</summary>
    public void Teleport(double position)
    {
        Stop();
        start = Destination = position;
    }
}
