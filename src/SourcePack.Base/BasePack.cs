using SourcePacks;

namespace SourcePack.Base;

/// <summary>
/// Engine/SDK entities shared by every Source game: the classes first defined in base.fgd (SDK 2013 and Portal 2-branch copies, see
/// Generated/BaseFgd.g.cs) plus engine classes no FGD lists. Hand-written partial classes add I/O semantics and runtime logic.
/// Regenerate the stubs with:
/// <c>packgen "&lt;HL2&gt;/hl2/gameinfo.txt" base.fgd src/SourcePack.Base/Generated/BaseFgd.g.cs --namespace SourcePack.Base
/// --fgd "&lt;SDK 2013 SP&gt;/bin/halflife2.fgd" --merge-fgd "&lt;INFRA&gt;/bin/INFRA.fgd" --used-in ...</c> (docs/architecture.md).
/// </summary>
public sealed class BasePack : IGamePack
{
    public string Id => "base";
    public string Name => "Source engine base";
    public IReadOnlyList<string> DependsOn => [];
    public GameDetection Detection => GameDetection.Any;

    public void Register(PackRegistrar registrar)
    {
        registrar.CommonInputs(CommonInputs);
        GeneratedHandlers.Register(registrar);
        EngineHandlers.Register(registrar);
        SensorClasses.Register(registrar);
        SmallerClasses.Register(registrar);
        SilentClasses.Register(registrar);
    }

    /// <summary>
    /// CBaseEntity inputs (game/server/baseentity.cpp datadesc) plus the Portal 2-branch VScript and transform inputs every entity takes.
    /// The world simulates Kill, KillHierarchy, AddOutput, FireUser1-4 and Use; the rest are presentation the host applies.
    /// </summary>
    public static readonly IoPort[] CommonInputs =
    [
        new("Kill", "void", "Removes the entity; events it already queued still fire."),
        new("KillHierarchy", "void", "Removes the entity and everything parented to it."),
        new("Use", "void", "Calls the entity's Use, as a +use or a trigger target would."),
        new("AddOutput", "string", "\"<key> <value>\" sets a keyvalue; \"<output> <target>:<input>:<param>:<delay>:<times>\" adds a connection."),
        new("FireUser1", "string", "Fires OnUser1.", ["OnUser1"]),
        new("FireUser2", "string", "Fires OnUser2.", ["OnUser2"]),
        new("FireUser3", "string", "Fires OnUser3.", ["OnUser3"]),
        new("FireUser4", "string", "Fires OnUser4.", ["OnUser4"]),
        new("SetParent", "string", "Parents the entity to the named entity."),
        new("SetParentAttachment", "string", "Moves to and parents to an attachment of the parent model."),
        new("SetParentAttachmentMaintainOffset", "string", "Parents to an attachment, keeping the current offset."),
        new("ClearParent", "void", "Unparents the entity."),
        new("Alpha", "integer", "Sets render alpha (0-255)."),
        new("Color", "color255", "Sets render colour."),
        new("SetDamageFilter", "string", "Sets the damage filter entity."),
        new("EnableDamageForces", "void"), new("DisableDamageForces", "void"),
        new("EnableShadow", "void"), new("DisableShadow", "void"),
        new("DispatchEffect", "string"), new("DispatchResponse", "string"),
        new("AddContext", "string"), new("RemoveContext", "string"), new("ClearContext", "void"),
        new("SetTeam", "integer"), new("AlternativeSorting", "bool"),
        new("RunScriptFile", "string", "Portal 2 branch: runs a VScript file in the entity's scope."),
        new("RunScriptCode", "string", "Portal 2 branch: runs a line of VScript."),
        new("CallScriptFunction", "string", "Portal 2 branch: calls a function in the entity's script scope."),
        new("SetLocalOrigin", "vector"), new("SetLocalAngles", "vector"), new("SetAbsOrigin", "vector"), new("SetAbsAngles", "vector"),
        new("DisableDraw", "void"), new("EnableDraw", "void"),
        new("DisableReceivingFlashlight", "void"), new("EnableReceivingFlashlight", "void"),
        new("DisableDrawInFastReflection", "void"), new("EnableDrawInFastReflection", "void"),
    ];
}
