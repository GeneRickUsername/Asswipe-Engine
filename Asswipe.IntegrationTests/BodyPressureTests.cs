using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What pressure does to a body, what holds it off, and the air in a worn tank.</summary>
public sealed class BodyPressureTests
{
    private const float Normal = 101.325f;
    private static readonly Lung[] Lungs = [new(new LungPrototype(), 1f), new(new LungPrototype(), 1f)];

    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(3, 0.25)]
    [InlineData(6, 0)]
    [InlineData(26, 0)] // 11 km up
    [InlineData(400, 0)]
    [InlineData(800, 0.5)]
    [InlineData(1200, 1)]
    public void DamageGrowsWithTheDistanceFromWhatIsSafe(double pressure, double harm)
    {
        var limits = new PressureLimitsComponent();
        Assert.Equal((float)harm, BodyPressureSystem.Harm(limits, (float)pressure, limits.Least, limits.Most), 1e-4f);
    }

    [Fact]
    public void AHideCoversEverythingButTheMouth()
    {
        var hide = new PressureProtectionComponent { Covers = [PressureProtectionComponent.Skin] };
        Assert.True(hide.Protects("hand.L") && hide.Protects("chest"));
        Assert.False(hide.Protects(PressureLimitsComponent.Mouth));
    }

    [Fact]
    public void ATearOpensOnePlaceAndOnlyWhatIsWorn()
    {
        using var world = World.Create();
        var body = world.Create(new TransformlessBody());
        PressureProtectionComponent Suit() => new() { Covers = ["chest", "hand.L"], TearsAt = 5f, Leaks = 1f };
        var worn = world.Create(Suit(), new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = body });
        var held = world.Create(Suit(), new ItemPlacementComponent { Kind = PlacementKind.Hand, Holder = body });
        Assert.Empty(WornGear.Tear(world, body, "hand.L", 4f));
        Assert.Equal(worn, Assert.Single(WornGear.Tear(world, body, "hand.L", 6f)));
        Assert.Empty(WornGear.Tear(world, body, "hand.L", 6f)); // it is already torn there
        Assert.False(worn.Get<PressureProtectionComponent>().Protects("hand.L"));
        Assert.True(worn.Get<PressureProtectionComponent>().Protects("chest"));
        Assert.True(held.Get<PressureProtectionComponent>().Protects("hand.L"));
        Assert.Single(WornGear.Protection(world, body));
    }

    [Fact]
    public void ATankIsBreathedAndLeaksUntilItIsEmpty()
    {
        using var world = World.Create();
        var body = world.Create(new TransformlessBody());
        var full = new Dictionary<string, float> { ["Oxygen"] = 10f };
        var tank = world.Create(new AirTankComponent { Holds = full }, new PressureProtectionComponent { Covers = ["Mouth", "head"], TearsAt = 1f, Leaks = 1f },
            new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = body });
        void Second() => WornGear.Use(world, body, tank, tank.Get<AirTankComponent>().Gives(Air.Vacuum), Lungs, 0.3f, 1f, 10f);

        Assert.Equal(tank, WornGear.Tank(world, body));
        Assert.Equal(1f, Breath.Share(Lungs, tank.Get<AirTankComponent>().Gives(Air.Vacuum)), 1e-4f);
        for (int i = 0; i < 60; i++) Second();
        Assert.Equal(7f, tank.Get<AirTankComponent>().Litres, 0.01f); // 0.3 L a minute, ten times faster
        Assert.Equal(10f, full["Oxygen"]); // what other tanks of the kind share is untouched
        WornGear.Tear(world, body, "head", 5f);
        for (int i = 0; i < 10; i++) Second();
        Assert.Equal(0f, tank.Get<AirTankComponent>().Litres);
        Assert.Equal(Entity.Null, WornGear.Tank(world, body));
    }

    [Fact]
    public void ATankGivesNoLessThanThePressureOutside()
    {
        var tank = new AirTankComponent { Holds = new() { ["Oxygen"] = 10f } };
        Assert.Equal(30f, tank.Gives(Air.Vacuum).Pressure);
        Assert.Equal(Normal, tank.Gives(Air.Of(Normal, 15f, Blocks.Air.Breathable)).Pressure);
    }

    [Fact]
    public void ALimbTakesItsOwnDamage()
    {
        var limbs = new LimbConditionComponent();
        limbs.Hurt(Limb.ArmL, 1f); limbs.Hurt(Limb.ArmR, 2f); limbs.Hurt(Limb.LegL, 3f); limbs.Hurt(Limb.LegR, 4f);
        Assert.Equal((1f, 2f, 3f, 4f), (limbs.ArmL, limbs.ArmR, limbs.LegL, limbs.LegR));
    }

    [Fact]
    public void ATearArrivesAsItWasSent()
    {
        var writer = new NetDataWriter();
        new GearTornMessage { BodyNetId = 7, Place = "hand.L", Damage = 12f }.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = new GearTornMessage();
        read.Deserialize(reader);
        Assert.Equal((0, 7u, "hand.L", 12f), (reader.AvailableBytes, read.BodyNetId, read.Place, read.Damage));
    }

    private struct TransformlessBody;
}
