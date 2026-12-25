using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Systems.Furniture;

namespace Asswipe.Shared.Machines;

/// <summary>The pedals of a machine: who can press them, and with which foot. Server and client go by the same rules.</summary>
public static class Pedals
{
    private static readonly QueryDescription All = new QueryDescription().WithAll<PedalComponent, MachineControlComponent>();

    /// <summary>The leg that presses a pedal: the right one, or the left one if that doesn't work. Null when neither does, or they don't sit.</summary>
    public static Limb? Foot(Entity character)
    {
        if (!character.IsAlive() || !character.Has<SeatedComponent>() || ChairSystem.LimpOrDead(character)) return null;
        return LimbConditionComponent.Works(character, Limb.LegR) ? Limb.LegR : LimbConditionComponent.Works(character, Limb.LegL) ? Limb.LegL : null;
    }

    /// <summary>A machine's pedal of a kind, or <see cref="Entity.Null"/>.</summary>
    public static Entity Find(World world, Entity machine, PedalKind kind)
    {
        var found = Entity.Null;
        world.Query(in All, (Entity e, ref PedalComponent pedal, ref MachineControlComponent control) => { if (control.Machine == machine && pedal.Kind == kind) found = e; });
        return found;
    }

    /// <summary>Puts the foot on a pedal and presses it down, or takes it off.</summary>
    public static void Press(ref MachineOperatorComponent op, Entity pedal)
    {
        if (op.Foot != pedal) LetGo(ref op);
        if (pedal == Entity.Null) return;
        ref var control = ref pedal.Get<MachineControlComponent>();
        (op.Foot, control.Grabbed, control.Target) = (pedal, true, control.Max);
    }

    public static void LetGo(ref MachineOperatorComponent op)
    {
        if (op.Foot != Entity.Null && op.Foot.IsAlive() && op.Foot.Has<MachineControlComponent>()) op.Foot.Get<MachineControlComponent>().Grabbed = false;
        op.Foot = Entity.Null;
    }
}
