using System.Numerics;
using Asswipe.Engine;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.ServerTests;

[Collection("Core")]
public sealed class CorpseBagTests
{
    [Fact]
    public void AdaptiveDelay_ScalesBetweenFiveMinutesAndThirtySecondsByOriginRagdolls()
    {
        Assert.Equal(300f, CorpseBagComponent.ComputeDelaySeconds(0), 3);
        Assert.Equal(300f, CorpseBagComponent.ComputeDelaySeconds(6), 3);
        Assert.Equal(30f, CorpseBagComponent.ComputeDelaySeconds(30), 3);
        Assert.Equal(30f, CorpseBagComponent.ComputeDelaySeconds(300), 3);

        float prev = CorpseBagComponent.ComputeDelaySeconds(6);
        for (int n = 7; n <= 30; n++)
        {
            float current = CorpseBagComponent.ComputeDelaySeconds(n);
            Assert.True(current < prev, $"Expected delay at {n} ragdolls ({current}s) < delay at {n - 1} ({prev}s).");
            Assert.InRange(current, 30f, 300f);
            prev = current;
        }
    }

    [Fact]
    public void BagColor_IsNeutralGrayForUnaligned_AndFactionColorForFactions()
    {
        var gray = CorpseBagComponent.ResolveBaseColor(FactionId.Neutral);
        Assert.Equal(CorpseBagComponent.NeutralGray, gray);

        foreach (var faction in new[] { FactionId.Blue, FactionId.Red, FactionId.Purple })
        {
            var expected = new FactionComponent { Faction = faction }.Color;
            var resolved = CorpseBagComponent.ResolveBaseColor(faction);
            Assert.Equal(new Vector3(expected.X, expected.Y, expected.Z), resolved);

            var slotsA = CorpseBagComponent.BuildMaterialSlots(faction);
            var slotsB = CorpseBagComponent.BuildMaterialSlots(faction);
            Assert.NotSame(slotsA, slotsB);
            Assert.Equal(4, slotsA.Count);
            Assert.Equal(resolved, slotsA[0].ColorA);
            Assert.Equal(SurfaceMaterial.Metal, slotsA[2].Type);
        }
    }

    [Fact]
    public void CorpseBagPrototype_LoadsWithGridMaterialAndComponent()
    {
        using var core = new Core(server: true);
        var proto = IoCManager.Resolve<PrototypeManager>();
        proto.LoadPrototypesFromDirectory(Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes"));

        Assert.True(proto.HasEntityPrototype("CorpseBag"));
        var bag = proto.SpawnFromPrototype("CorpseBag");
        Assert.True(core.World.IsAlive(bag));
        Assert.True(core.World.Has<CorpseBagComponent>(bag));
        Assert.True(core.World.Has<InventoryGridComponent>(bag));
        Assert.True(core.World.Has<MaterialComponent>(bag));
        Assert.True(core.World.Has<ItemComponent>(bag));
        Assert.Equal(4, core.World.Get<MaterialComponent>(bag).Slots?.Count);
    }
}
