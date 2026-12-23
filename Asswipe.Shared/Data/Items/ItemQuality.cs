using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Data.Items;

/// <summary>How well things are made: -2 shoddy, -1 inferior, 0 normal, 1 superior, 2 masterwork.</summary>
public static class ItemQuality
{
    public const int Worst = -2, Best = 2;
    private static readonly string[] Names = ["shoddy", "inferior", "normal", "superior", "masterwork"];

    public static string Name(int quality) => Names[Math.Clamp(quality, Worst, Best) - Worst];

    /// <summary>An item's own quality. Nothing, or an item that doesn't say, is normal.</summary>
    public static int Of(Entity item) =>
        SkeletonHierarchy.IsAlive(item) && item.Has<ItemQualityComponent>() ? Math.Clamp(item.Get<ItemQualityComponent>().Quality, Worst, Best) : 0;

    /// <summary>The average, rounded. Exact halves go toward normal.</summary>
    public static int Average(IEnumerable<int> qualities)
    {
        int sum = 0, count = 0;
        foreach (int quality in qualities) (sum, count) = (sum + quality, count + 1);
        return Average(sum, count);
    }

    /// <summary>The same for qualities that are added up already.</summary>
    public static int Average(int sum, int count)
    {
        if (count == 0) return 0;
        int size = (2 * Math.Abs(sum) + count - 1) / (2 * count);
        return Math.Sign(sum) * size;
    }

    /// <summary>
    /// What someone fights with: the quality of the weapon in hand, and the average of the armor they wear. Only pieces that
    /// can stop something count: a belt is no armor.
    /// </summary>
    public static (int Weapon, int Armor) InFight(Entity fighter)
    {
        if (!SkeletonHierarchy.IsAlive(fighter)) return default;
        int armor = fighter.Has<WornArmorComponent>() && fighter.Get<WornArmorComponent>().Pieces is { } pieces
            ? Average(pieces.Where(p => SkeletonHierarchy.IsAlive(p) && p.Has<ArmorPieceComponent>() && p.Get<ArmorPieceComponent>().Panels is { Count: > 0 }).Select(Of))
            : 0;
        return (Of(new WeaponView(fighter).Held), armor);
    }
}
