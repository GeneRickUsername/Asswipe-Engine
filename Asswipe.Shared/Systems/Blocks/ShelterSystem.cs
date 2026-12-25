using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Blocks;

/// <summary>
/// "Is this place shut in by blocks?" Whoever runs the world knows its rooms from <see cref="RoomAirSystem"/>, but clients don't, and they move their
/// own bodies. This goes only by the blocks, which everyone has.
/// </summary>
public sealed class ShelterSystem : EntitySystem
{
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private readonly Dictionary<Entity, Shelter> _known = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void Update(float deltaTime)
    {
        foreach (var gone in _known.Keys.Where(e => !e.IsAlive()).ToList()) _known.Remove(gone);
    }

    [Event]
    public void OnBlockChanged(Entity<BlockGridComponent> ent, ref BlockChangedEvent ev) => _known.Remove(ent.Owner);

    /// <summary>Whether a grid of the same space shuts a point in.</summary>
    public bool Shut(Vector3D<double> point)
    {
        bool shut = false;
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            if (shut || g.Grid == null) return;
            if (!_known.TryGetValue(e, out var shelter) || shelter.Grid != g.Grid) _known[e] = shelter = new Shelter(g.Grid, Core.Blocks);
            shut = shelter.Shut(BlockCell.At(BlockGridSystem.ToGrid(t, point)));
        });
        return shut;
    }
}
