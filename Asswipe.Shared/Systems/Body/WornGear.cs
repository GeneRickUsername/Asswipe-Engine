using Arch.Core.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;

namespace Asswipe.Shared.Systems.Body;

/// <summary>What a body wears against bad air, the same for the client that runs the body and the server that runs the tanks.</summary>
public static class WornGear
{
    /// <summary>Everything the body wears. The server keeps no list on the body, so there the items say it.</summary>
    public static List<Entity> On(World world, Entity body)
    {
        if (body.Has<WornArmorComponent>()) return body.Get<WornArmorComponent>().Pieces?.Where(SkeletonHierarchy.IsAlive).ToList() ?? [];
        return ItemPlacements.In(world, body).Where(item => item.Get<ItemPlacementComponent>().Kind == PlacementKind.Worn).ToList();
    }

    /// <summary>What holds pressure off the body: its own hide and what it wears.</summary>
    public static List<PressureProtectionComponent> Protection(World world, Entity body) =>
        On(world, body).Prepend(body).Where(e => e.Has<PressureProtectionComponent>()).Select(e => e.Get<PressureProtectionComponent>()).ToList();

    /// <summary>The tank the body breathes from; <see cref="Entity.Null"/> when it has none with air in it.</summary>
    public static Entity Tank(World world, Entity body)
    {
        foreach (var item in On(world, body))
            if (item.Has<AirTankComponent>() && item.Get<AirTankComponent>().Litres > AirTankComponent.Empty) return item;
        return Entity.Null;
    }

    /// <summary>Uses up a worn tank: what the lungs take from it, and what gets out through tears.</summary>
    /// <param name="wants">Litres a minute the body wants.</param>
    /// <param name="scale">How many times faster than real air is used up.</param>
    public static void Use(World world, Entity body, Entity tank, in Air air, IReadOnlyList<Lung> lungs, float wants, float seconds, float scale)
    {
        ref var holds = ref tank.Get<AirTankComponent>();
        foreach (var lung in lungs)
        {
            float have = holds.Holds.GetValueOrDefault(lung.Kind.TakesIn);
            if (have > 0f) holds.Lose((float)Breath.Taken(lung, lungs.Count, air, wants, seconds, scale) / have); // what it breathes out is let go
        }
        float leak = Protection(world, body).Sum(p => p.Leaks * p.Torn.Count) * seconds;
        if (leak > 0f && holds.Litres > 0f) holds.Lose(leak / holds.Litres);
        if (holds.Litres <= AirTankComponent.Empty) holds.Lose(1f);
    }

    /// <summary>Tears what the body wears at a place. Returns the items that were torn.</summary>
    public static List<Entity> Tear(World world, Entity body, string place, float damage)
    {
        var torn = new List<Entity>();
        foreach (var item in On(world, body))
        {
            if (!item.Has<PressureProtectionComponent>()) continue;
            ref var p = ref item.Get<PressureProtectionComponent>();
            if (p.TearsAt <= 0f || damage < p.TearsAt || !p.Protects(place)) continue;
            p.Torn = [.. p.Torn, place];
            torn.Add(item);
        }
        return torn;
    }
}
