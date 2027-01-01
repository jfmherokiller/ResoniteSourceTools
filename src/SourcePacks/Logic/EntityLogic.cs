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
    /// <summary>Starts a sound file or script entry on this entity, replacing what <paramref name="channel"/> plays. Blank names and "0" are silent.</summary>
    protected void Play(string channel, string? sound, float volume = 1, float pitch = 100, float level = SoundRequest.NormalLevel, float fade = 0, SimEntity? from = null)
    {
        if (SoundRequest.IsSilent(sound)) return;
        World.Sounds.Enqueue(new(Self, channel, SoundAction.Play, sound, volume, pitch, level, fade, from));
    }
    protected void StopSound(string channel, float fade = 0) => World.Sounds.Enqueue(new(Self, channel, SoundAction.Stop, Fade: fade));
    /// <summary>Sets volume or pitch of what plays, over whatever the script says.</summary>
    protected void ChangeSound(string channel, float? volume = null, float? pitch = null, float fade = 0) => World.Sounds.Enqueue(new(Self, channel, SoundAction.Change, null, volume, pitch, null, fade));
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

/// <summary>Someone who walks. The host draws them at <see cref="Position"/>, facing <see cref="Yaw"/>.</summary>
public interface ICharacterLogic
{
    Vector3 Position { get; }
    /// <summary>Degrees.</summary>
    float Yaw { get; }
    bool Visible { get; }
    /// <summary>On the way somewhere.</summary>
    bool Walking { get; }
    /// <summary>A script holds them.</summary>
    bool Scripted => false;
    /// <summary>For the host: called before they are sent somewhere, while they go along with something they stand on.</summary>
    Action? Leaving { get; set; }
    /// <summary>Puts them somewhere at once.</summary>
    void Place(Vector3 at, float facing);
}

/// <param name="Travel">How far one run of it takes a character that faces +x; <paramref name="Turn"/> = degrees it turns them. A looping one stays in place and is moved along at this pace.</param>
public readonly record struct SequenceInfo(float Seconds, bool Looping, Vector3 Travel, float Turn)
{
    /// <summary>Moments in it that scripts wait for (SCRIPT_EVENT_FIREEVENT): seconds, number of the script's OnScriptEvent output.</summary>
    public IReadOnlyList<(float At, int Number)> Events { get; init; } = [];
}

/// <summary>Something whose model changes its materials while the map runs: the numbers on a lift, a button that lights up.</summary>
public interface ISkinnedLogic
{
    int Skin { get; }
}

/// <summary>One event of a choreographed scene (SourceFormats.Choreo.ChoreoEvent).</summary>
public sealed record SceneCue(string Actor, string Type, float Start, float End, string Param, string Param2, bool Resume, int Loops, float Distance = 0)
{
    public float[] Ramp { get; init; } = [];
    public float[] Marks { get; init; } = [];

    /// <summary>It only ever shows the first part of its animation, often one moment of it. Its clip mustn't fade in from the pose below then; clips named "doing+=gesture" don't.</summary>
    public string Clip => Marks.Length > 0 && Marks[^1] < 0.5f ? "=" + Param : Param;

    /// <summary>How much of it shows this many seconds after its start.</summary>
    public float Weight(double at) => Ramp.Length == 0 ? 1 : Between(Ramp, (float)at, 0, Math.Max(0, End - Start), 0);
    /// <summary>Where the animation is (0-1) at a share of the event.</summary>
    public float Cycle(double share) => Marks.Length == 0 ? (float)share : Between(Marks, (float)share, 0, 1, 1);

    /// <summary>On a line through points (x, y), ..., which starts at (from, 0) and ends at (to, last).</summary>
    static float Between(float[] points, float x, float from, float to, float last)
    {
        var (a, u) = (from, 0f);
        for (var i = 0; i <= points.Length; i += 2)
        {
            var (b, v) = i < points.Length ? (points[i], points[i + 1]) : (to, last);
            if (x <= b) return b - a < 1e-6f ? v : u + (v - u) * Math.Clamp((x - a) / (b - a), 0, 1);
            (a, u) = (b, v);
        }
        return last;
    }
}

public enum SoundAction { Play, Stop, Change }

/// <summary>What an entity's code asks of the sound system.</summary>
/// <param name="Sound">A path under sound/ (.wav, .mp3) or a script entry. An entry's own volume, pitch and level win over the ones given here, as in EmitSound.</param>
/// <param name="Volume">0-1.</param>
/// <param name="Level">dB; 0 = heard everywhere alike.</param>
/// <param name="From">The entity it comes from, when it isn't <paramref name="Entity"/>.</param>
public readonly record struct SoundRequest(SimEntity Entity, string Channel, SoundAction Action, string? Sound = null, float? Volume = null, float? Pitch = null, float? Level = null, float Fade = 0, SimEntity? From = null)
{
    /// <summary>As loud wherever somebody is, whatever its script says.</summary>
    public bool Everywhere { get; init; }
    /// <summary>SNDLVL_NORM.</summary>
    public const float NormalLevel = 75;
    public static bool IsSilent(string? sound) => string.IsNullOrWhiteSpace(sound) || sound == "0" || sound.EndsWith(".Null", StringComparison.OrdinalIgnoreCase);
}

/// <param name="AtOnce">Stop: what is in the air goes too, instead of living its time out.</param>
public readonly record struct ParticleRequest(SimEntity Entity, string Effect, bool Start, bool AtOnce = false);

/// <summary>A choreographed scene, for scripts that ask about it.</summary>
public interface ISceneLogic
{
    bool Playing { get; }
    bool Paused { get; }
    double Length { get; }
    bool Speaks(SimEntity who);
    /// <summary>Somebody is saying something in it right now.</summary>
    bool Talking { get; }
}

/// <summary>An entity that makes sounds: every name it may play, known before anything runs, so a host can fetch them.</summary>
public interface ISoundLogic
{
    IEnumerable<string?> Sounds { get; }
}

/// <summary>An entity that says itself where it is and how it is turned.</summary>
public interface IPlacedLogic
{
    /// <summary>False = it is still where the map put it.</summary>
    bool Moved { get; }
    System.Numerics.Vector3 Position { get; }
    System.Numerics.Vector3 Angles { get; }
    bool Visible => true;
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
    /// <summary>Seconds into the sequence at which it was started.</summary>
    float From => 0;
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
