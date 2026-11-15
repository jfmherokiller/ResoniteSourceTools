using SourcePacks;

namespace SourcePacks.TestPack;

/// <summary>The "empty test pack": serves every game and handles worldspawn with a handler that adds nothing.</summary>
public sealed class TestPack : IGamePack
{
    public string Id => "test";
    public string Name => "Test pack";
    public IReadOnlyList<string> DependsOn => [];
    public GameDetection Detection => GameDetection.Any;

    public void Register(PackRegistrar registrar) => registrar.Handle("worldspawn", new EmptyHandler());

    sealed class EmptyHandler : EntityHandler;
}
