using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Data.Items;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the quality of weapons and armor is worth in a fight.</summary>
public sealed class ItemQualityTests
{
    private static (int Weapon, int Armor) Ask(World world, int? weapon, params (int Quality, bool Plated)[] armor)
    {
        var fighter = world.Create(new WornArmorComponent());
        if (weapon is { } quality)
        {
            var sword = world.Create(new WeaponItemComponent(), new ItemQualityComponent { Quality = quality });
            var hand = world.Create(new HandComponent { Held = sword });
            fighter.Add(new HandsComponent { Hands = [hand] });
            fighter.Add(new ActiveHandComponent { Hand = hand });
        }
        foreach (var (q, plated) in armor)
        {
            var piece = new ArmorPieceComponent();
            if (plated) piece.Panels.Add(new ArmorPanelDefinition());
            fighter.Get<WornArmorComponent>().Pieces.Add(world.Create(piece, new ItemQualityComponent { Quality = q }));
        }
        return ItemQuality.InFight(fighter);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TheWeaponInHandCounts(int quality)
    {
        using var world = World.Create();
        Assert.Equal((quality, 0), Ask(world, quality));
    }

    [Fact]
    public void ArmorIsTheAverageOfItsPieces()
    {
        using var world = World.Create();
        Assert.Equal((0, 2), Ask(world, null, (2, true), (2, true), (1, true), (-2, false))); // the last one is a belt
        Assert.Equal((1, 2), Ask(world, 1, (2, true)));
        Assert.Equal((0, 0), Ask(world, null));
    }

    [Fact]
    public void HalvesGoTowardNormal()
    {
        Assert.Equal((0, 0, 1, -1), (ItemQuality.Average([1, 0]), ItemQuality.Average([-1, 0]), ItemQuality.Average([1, 2]), ItemQuality.Average([-2, -1])));
        Assert.Equal((1, 2, 0), (ItemQuality.Average([2, 0, 0]), ItemQuality.Average([2, 2, 1]), ItemQuality.Average([])));
    }

    [Fact]
    public void DamageNeverGoesBelowNothing()
    {
        var hit = DamageInput.Melee(DamageType.Blade, 1f, 10f, 1.5f);
        hit.AddDamage(-2f);
        Assert.Equal(0f, hit.BaseDamage);
        hit.AddDamage(2f);
        Assert.Equal(2f, hit.BaseDamage);
    }
}
