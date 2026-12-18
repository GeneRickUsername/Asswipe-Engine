using Asswipe.Client.Systems.Editor;
using Asswipe.Shared.Animation;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The pose graph editor saves a weapon's graph into the combatGraph file the weapon names.</summary>
public sealed class PoseGraphAuthoringTests
{
    [Fact]
    public void GraphDocumentsAreFoundById()
    {
        string root = PoseAuthoring.ResolveSourcePrototypesDirectory();
        string? hammer = PoseGraphAuthoring.FindWeaponFile(root, "HammerGraph");
        string? sword = PoseGraphAuthoring.FindWeaponFile(root, "SwordGraph");
        Assert.NotNull(hammer);
        Assert.EndsWith("HammerGraph.yml", hammer);
        Assert.NotNull(sword);
        Assert.EndsWith("SwordGraph.yml", sword);
        Assert.Null(PoseGraphAuthoring.FindWeaponFile(root, "NoSuchGraph"));
    }

    [Fact]
    public void WeaponDocumentsAreStillFoundById()
    {
        string root = PoseAuthoring.ResolveSourcePrototypesDirectory();
        string? fists = PoseGraphAuthoring.FindWeaponFile(root, "Fists");
        Assert.NotNull(fists);
        Assert.EndsWith("Fists.yml", fists);
    }
}
