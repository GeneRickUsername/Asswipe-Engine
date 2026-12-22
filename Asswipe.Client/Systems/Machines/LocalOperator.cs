using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Machines;

internal static class LocalOperator
{
    private static readonly QueryDescription Operators = new QueryDescription().WithAll<CombatMovementComponent, MachineOperatorComponent>();

    /// <summary>The local player while it operates a machine, or <see cref="Entity.Null"/>.</summary>
    public static Entity Find(World world)
    {
        Entity found = Entity.Null;
        world.Query(in Operators, (Entity e) =>
        {
            if (found == Entity.Null && e.Get<CombatMovementComponent>().PlayerControlled) found = e;
        });
        return found;
    }
}
