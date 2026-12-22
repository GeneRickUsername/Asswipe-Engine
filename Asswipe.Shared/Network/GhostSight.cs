using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Items;

namespace Asswipe.Shared.Network;

/// <summary>What the server sends of ghosts, and to whom. Who counts as a ghost is <see cref="GhostRules"/>' business.</summary>
public static class GhostSight
{
    public static bool Sees(ClientSession session) => GhostRules.IsGhost(session) || session.PlayerEntity.Has<GhostSightComponent>();

    /// <param name="own">The viewer's own ghost, or <see cref="Entity.Null"/>.</param>
    /// <param name="seesGhosts">See <see cref="Sees"/>.</param>
    public static bool Visible(Entity entity, Entity own, bool seesGhosts)
    {
        // A player's own ghost is already on its screen.
        if (entity.Has<GhostBodyComponent>()) return seesGhosts && entity != own;
        if (!entity.Has<ItemPlacementComponent>()) return true;
        var ghost = ItemPlacements.Carrier(entity);
        if (ghost == Entity.Null || !ghost.Has<GhostBodyComponent>()) return true;
        var placement = entity.Get<ItemPlacementComponent>();
        if (placement.Kind == PlacementKind.Worn) return false; // its bag, which its player has too
        // Everyone sees what is in a ghost's hands; what is in its bags is its own business.
        return ghost == own || placement.Kind == PlacementKind.Hand;
    }
}
