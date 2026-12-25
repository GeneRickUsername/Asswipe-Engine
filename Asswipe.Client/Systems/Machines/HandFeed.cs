using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Moves stacks from someone's hands into a machine.</summary>
internal static class HandFeed
{
    /// <summary>Whether they have any of it in a hand.</summary>
    public static bool Holds(Entity who, string material) =>
        who != Entity.Null && who.IsAlive() && who.Has<HandsComponent>() && HandsSystem.All(who).Any(hand =>
            HandsSystem.Held(hand) is var held && held != Entity.Null && held.IsAlive() && held.Has<BuildMaterialComponent>() && held.Get<BuildMaterialComponent>().Material == material);

    /// <summary>Takes up to <paramref name="most"/> of a build material out of all their hands. Returns how many it took.</summary>
    public static int Take(EntitySystem owner, HandsSystem hands, Entity who, string material, int most)
    {
        if (who == Entity.Null || !who.IsAlive() || !who.Has<HandsComponent>()) return 0;
        int taken = 0;
        foreach (var hand in HandsSystem.All(who))
        {
            var held = HandsSystem.Held(hand);
            if (held == Entity.Null || !held.IsAlive() || !held.Has<BuildMaterialComponent>() || held.Get<BuildMaterialComponent>().Material != material) continue;
            int count = held.Get<BuildMaterialComponent>().Count, fed = Math.Min(count, most - taken);
            if (fed <= 0) continue;
            if (fed < count) held.Get<BuildMaterialComponent>().Count = count - fed;
            else if (hands.LetGo(who, held)) owner.DespawnEntity(held);
            else continue;
            taken += fed;
        }
        return taken;
    }
}
