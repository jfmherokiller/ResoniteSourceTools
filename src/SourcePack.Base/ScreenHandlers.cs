using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>func_monitor (Func_Monitor.cpp): a func_brush that shows what the point_camera named by its 'target' sees.</summary>
sealed class MonitorHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Enable", "void"), new("Disable", "void"), new("Toggle", "void"), new("SetCamera", "string", "Shows another point_camera from now on.")];
    public override EntityLogic CreateLogic(SimEntity entity) => new MonitorLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("monitor", "target", "StartDisabled");
}

public sealed class MonitorLogic : EntityLogic
{
    string? camera;

    public bool On { get; private set; }
    public SimEntity? Camera => camera is { Length: > 0 } name && World.Find(name) is { Removed: false, Logic: CameraLogic } found ? found : null;

    protected override void Spawn() => (On, camera) = (!Bool("StartDisabled"), Key("target"));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": On = true; return true;
            case "disable": On = false; return true;
            case "toggle": On = !On; return true;
            case "setcamera": camera = d.Value.Text; return true;
        }
        return false;
    }
}

/// <summary>point_camera (point_camera.cpp): films for func_monitors while it's on.</summary>
sealed class CameraHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } =
    [
        new("SetOn", "void"), new("SetOff", "void"), new("SetOnAndTurnOthersOff", "void", "All other point_cameras go off."), new("ChangeFOV", "string", "\"degrees seconds\"; one second when only degrees are given."),
    ];
    public override EntityLogic CreateLogic(SimEntity entity) => new CameraLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("camera", "FOV", "spawnflags");
}

public sealed class CameraLogic : EntityLogic
{
    double from, to, since, takes;

    public bool On { get; private set; }

    /// <summary>Degrees across.</summary>
    public double Fov => takes <= 0 ? to : from + (to - from) * Math.Clamp((Now - since) / takes, 0, 1);

    protected override void Spawn() => (On, from, to) = (!Flag(1), Float("FOV", 90), Float("FOV", 90));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "seton": On = true; return true;
            case "setoff": On = false; return true;
            case "setonandturnothersoff":
                foreach (var other in World.Entities) if (other.Logic is CameraLogic c) c.On = false;
                On = true;
                return true;
            case "changefov":
                var parts = d.Value.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                (from, since, takes) = (Fov, Now, parts.Length > 1 ? IoValue.Atof(parts[1]) : 1);
                if (parts.Length > 0) to = IoValue.Atof(parts[0]);
                return true;
        }
        return false;
    }
}

public partial class EnvMicrophoneHandler
{
    public override EntityLogic CreateLogic(SimEntity entity) => new MicrophoneLogic();
}

/// <summary>env_microphone: what is heard near its 'target' also comes out of its speaker. Half-Life 2's Dr. Breen speaks in a small room below the station.</summary>
public sealed class MicrophoneLogic : EntityLogic
{
    string? speaker;
    bool on;

    /// <summary>Where it listens; null = it's off or has no speaker.</summary>
    public SimEntity? Ear => on && Speaker is not null ? Key("target") is { Length: > 0 } name && World.Find(name) is { } at ? at : Self : null;
    public SimEntity? Speaker => speaker is { Length: > 0 } name && World.Find(name) is { Removed: false } found ? found : null;
    public float Range => Float("MaxRange", 240);

    protected override void Spawn() => (on, speaker) = (!Bool("StartDisabled"), Key("SpeakerName"));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": on = true; return true;
            case "disable": on = false; return true;
            case "setspeakername": speaker = d.Value.Text; return true;
        }
        return false;
    }
}
