using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

// What Half-Life 2's last maps are made of.

/// <summary>
/// prop_vehicle_prisoner_pod (vehicle_prisoner_pod.cpp): whoever is in it sees the map from its seat and goes where the arm or rail it hangs on takes it. It is a view like a camera's: on a
/// monitor it fills the window, in a headset it is the floating screen. Getting out puts them where the pod is.
/// </summary>
public sealed class PodLogic : EntityLogic, IViewLogic
{
    public static readonly string[] Classes = ["prop_vehicle_prisoner_pod"];

    bool open;
    public bool On { get; private set; }
    public SimEntity? Viewer { get; private set; }
    public bool Holds => true;
    public float Fov => 0;
    public (Vector3 At, Quaternion Turn)? Flight => null;
    /// <summary>For a model without the point.</summary>
    public Vector3 Offset => new(0, 0, 48);
    public string? EyePoint => "vehicle_driver_eyes";
    public SimEntity? LookAt => null;
    public string? LookPoint => null;
    public bool Snaps => true;
    public bool Landing { get; set; }

    public void Disable() => On = false;

    void Leave()
    {
        if (!On) return;
        World.Teleport(Viewer ?? World.Player, World.Options.Place?.Invoke(Self) ?? Self.Vector("origin"), World.Options.Facing?.Invoke(Self) ?? Self.Vector("angles"));
        Landing = true;
        On = false;
        Effect("lets out");
        Fire("PlayerOff", Viewer ?? World.Player);
    }

    protected override void OnRemove() => Leave();

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "entervehicle" or "entervehicleimmediate":
                if (On) return true;
                Viewer = d.Activator?.ClassName == "player" ? d.Activator : null;
                Views.EndOthers(World, this);
                On = true;
                Effect("takes");
                Fire("PlayerOn", Viewer ?? World.Player);
                return true;
            case "exitvehicle": Leave(); return true;
            case "open": if (!open) Fire("OnOpen", Self); open = true; return true;
            case "close": if (open) Fire("OnClose", Self); open = false; return true;
            case "lock" or "unlock": return true;
        }
        return false;
    }
}

/// <summary>env_citadel_energy_core (citadel_effects.cpp): a ball of light that grows, shines and dies away.</summary>
public sealed class EnergyCoreLogic : EntityLogic
{
    const int NoParticles = 1, StartsOn = 2;
    string? shown;

    public static string[] Names(Func<string, string?> key)
    {
        var scale = float.TryParse(key("scale"), System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 1;
        var bare = int.TryParse(key("spawnflags"), out var f) ? f & NoParticles : 0;
        return [.. Enumerable.Range(0, 2).Select(state => FormattableString.Invariant($"env_citadel_energy_core {scale:0.##} {bare} {state}"))];
    }

    void Show(int state)
    {
        if (shown is not null) World.Particles.Enqueue(new(Self, shown, false));
        shown = state < 0 ? null : Names(Self.Get)[state];
        if (shown is not null) World.Particles.Enqueue(new(Self, shown, true));
    }

    protected override void Activate() { if (Flag(StartsOn)) Show(1); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startcharge": Show(0); return true;
            case "startdischarge": Show(1); return true;
            case "stop": Show(-1); return true;
        }
        return false;
    }
}

/// <summary>env_alyxemp: the light of Alyx's tool. The beam from it to what it opens isn't shown.</summary>
public sealed class AlyxEmpLogic : EntityLogic, ISoundLogic
{
    public static readonly string[] Names = ["env_alyxemp 0", "env_alyxemp 1"];
    const string Charge = "AlyxEmp.Charge", Discharge = "AlyxEmp.Discharge", Off = "AlyxEmp.Stop";
    IEnumerable<string?> ISoundLogic.Sounds => [Charge, Discharge, Off];
    string? shown;

    void Show(string? name, string sound)
    {
        if (shown is not null) World.Particles.Enqueue(new(Self, shown, false));
        if ((shown = name) is not null) World.Particles.Enqueue(new(Self, name!, true));
        Play("emp", sound);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startcharge": Show(Names[0], Charge); return true;
            case "startdischarge": Show(Names[1], Discharge); return true;
            case "stop": Show(null, Off); return true;
            case "settargetent": return true;
        }
        return false;
    }
}

/// <summary>
/// env_starfield (c_env_starfield.cpp): stars that fly at whoever looks. The game makes them 256 units in front of everybody's eyes; here they belong to the camera of the map that has the
/// view, since maps show them in scenes that are seen through one. More or fewer come in the steps of <see cref="Steps"/>.
/// </summary>
public sealed class StarfieldLogic : EntityLogic
{
    public static readonly float[] Steps = [0.15f, 0.3f, 0.6f, 1];
    public static string Name(float density) => FormattableString.Invariant($"env_starfield {Steps.MinBy(s => MathF.Abs(s - density)):0.##}");

    const double Often = 0.25;
    bool on;
    float density = 1;
    (SimEntity On, string Name)? shown;

    void Watch()
    {
        var eyes = on && density > 0 ? World.Entities.FirstOrDefault(e => !e.Removed && e.Logic is IViewLogic { On: true }) : null;
        (SimEntity, string)? now = eyes is null ? null : (eyes, Name(density));
        if (now != shown)
        {
            if (shown is var (was, name) && !was.Removed) World.Particles.Enqueue(new(was, name, false));
            shown = now;
            if (shown is var (to, next)) World.Particles.Enqueue(new(to, next, true));
        }
        if (on) Think(Often, Watch, "stars");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": on = true; Think(0.05, Watch, "stars"); return true; // its density comes at the same moment
            case "turnoff": on = false; CancelThink("stars"); Watch(); return true;
            case "setdensity": density = d.Value.AsFloat; return true;
        }
        return false;
    }
}
