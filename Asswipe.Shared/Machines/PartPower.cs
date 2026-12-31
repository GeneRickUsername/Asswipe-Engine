using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Machines;

/// <summary>What the net gives to a part that is fitted into a machine and reads one, like a lamp does.</summary>
public static class PartPower
{
    /// <summary>The level on its net. 0 when it is in no machine, or in one without a board.</summary>
    public static float Of(Entity part, out Entity machine)
    {
        machine = Entity.Null;
        if (!part.Has<MachineIndicatorComponent>()) return 0f;
        var fitted = part.Get<MachineIndicatorComponent>();
        if (fitted.Machine == Entity.Null || !SkeletonHierarchy.IsAlive(fitted.Machine) || !fitted.Machine.Has<MachineIndicatorStateComponent>()) return 0f;
        machine = fitted.Machine;
        var levels = machine.Get<MachineIndicatorStateComponent>().Levels;
        return fitted.Net.Length > 0 && fitted.Index >= 0 && fitted.Index < levels.Count ? levels[fitted.Index] : 0f;
    }
}
