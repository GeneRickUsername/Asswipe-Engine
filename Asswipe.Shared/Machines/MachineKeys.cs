using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Machines;

/// <summary>
/// What the move keys are for at a machine. While a hand holds part of it, the keys it is driven with (A and D for a steering wheel in
/// hand, W and S where it has pedals) belong to it. Any other move key walks away from it. The look key zooms out meanwhile, and lets go the next time.
/// </summary>
public static class MachineKeys
{
    /// <summary>A hand, the active one or the other, holds a control.</summary>
    public static bool Holds(in MachineOperatorComponent op) => IsControl(op.Grab) || IsControl(op.Held);

    /// <summary>The steering wheel a hand holds, or <see cref="Entity.Null"/>.</summary>
    public static Entity Wheel(in MachineOperatorComponent op) => Turns(op.Grab) ? op.Grab : Turns(op.Held) ? op.Held : Entity.Null;

    /// <summary>The move keys mean to walk away: one was pressed anew that the machine has no use for, and the body is free to walk.</summary>
    /// <param name="keys">Right (1) or left (-1), and ahead (1) or back (-1).</param>
    public static bool Leaves(World world, Entity character, Vector2 keys)
    {
        ref var op = ref character.Get<MachineOperatorComponent>();
        bool side = Fresh(ref op.SideUp, keys.X != 0f, Wheel(in op) != Entity.Null);
        bool ahead = Fresh(ref op.AheadUp, keys.Y != 0f, Holds(in op) && HasPedals(world, op.Machine));
        return (side || ahead) && !character.Has<HeldInPlaceComponent>();
    }

    /// <summary>Zooms out while a hand holds a control. False when that ends by the key again, or with nothing in hand any more: it leaves the machine.</summary>
    /// <param name="pressed">The key for it was pressed.</param>
    public static bool Look(ref MachineOperatorComponent op, bool pressed)
    {
        bool holds = Holds(in op);
        if (op.Away) return holds && !pressed;
        op.Away = pressed && holds;
        return true;
    }

    private static bool Fresh(ref bool up, bool down, bool used)
    {
        if (!down) up = true;
        else if (used) up = false;
        return down && up;
    }

    private static bool HasPedals(World world, Entity machine) =>
        Pedals.Find(world, machine, PedalKind.Gas) != Entity.Null || Pedals.Find(world, machine, PedalKind.Brake) != Entity.Null;

    private static bool IsControl(Entity e) => e != Entity.Null && e.IsAlive() && e.Has<MachineControlComponent>();
    private static bool Turns(Entity e) => IsControl(e) && e.Has<SteeringControlComponent>();
}
