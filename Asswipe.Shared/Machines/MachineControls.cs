using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>A machine's spawned controls by their index.</summary>
public static class MachineControls
{
    private static readonly QueryDescription All = new QueryDescription().WithAll<MachineControlComponent>();

    public static Entity Find(World world, Entity machine, int index)
    {
        Entity found = Entity.Null;
        if (index < 0) return found;
        world.Query(in All, (Entity e) =>
        {
            var c = e.Get<MachineControlComponent>();
            if (c.Machine == machine && c.Index == index) found = e;
        });
        return found;
    }

    public static sbyte IndexOf(Entity control) =>
        control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>()
            ? (sbyte)Math.Clamp(control.Get<MachineControlComponent>().Index, -1, sbyte.MaxValue)
            : (sbyte)-1;
}
