using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Reactions;

namespace Asswipe.Shared.Systems.Building;

/// <summary>Working with heat throws sparks, which set off gas that burns.</summary>
public sealed class TorchSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _air = default!;
    [Dependency] private ReactionSystem _reactions = default!;
    [Dependency] private BuildingSystem _building = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    [Event]
    public void OnWorked(ref BuildWorkedEvent ev)
    {
        if (ev.Move.Needs.ContainsKey(ToolRating.Heating) && _air.ZoneAt(ev.Point) is { } zone) _reactions.Start(zone, _building.Rules.TorchStarts);
    }
}
