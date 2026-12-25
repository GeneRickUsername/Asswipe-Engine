using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Systems.Cars;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>
/// Entering and leaving a machine: who may operate it, and when they must stop. Static over a world so the server, the
/// client's Alt-click and the tests all use the same rules. See machine-interaction/DESIGN.md section 7.
/// </summary>
public static class MachineInteraction
{
    /// <summary>World position of the machine's pick point (the middle of its panel).</summary>
    public static Vector3D<double> PickPoint(in TransformComponent t, in MachineComponent m) =>
        t.Position + Vector3.Transform(m.PickCenter * t.Scale, t.Rotation).ToDouble();

    /// <summary>The machine this character is operating, or <see cref="Entity.Null"/>.</summary>
    public static Entity Operating(World world, Entity character) =>
        character.IsAlive() && character.Has<MachineOperatorComponent>() ? character.Get<MachineOperatorComponent>().Machine : Entity.Null;

    /// <summary>Why a character cannot operate a machine now (null = it can).</summary>
    public static string? WhyNot(World world, Entity character, Entity machine) =>
        Refusal(character, machine) ?? (TooFar(character, machine) ? "out of reach" : null);

    /// <summary>Why a character could not operate a machine even if it stood at it (null = it could).</summary>
    public static string? Refusal(Entity character, Entity machine)
    {
        if (!character.IsAlive() || !machine.IsAlive() || !machine.Has<MachineComponent>()) return "not a machine";
        if (character.Has<DeadComponent>()) return "dead";
        if (IsRagdolled(character)) return "ragdolled";
        if (character.Has<MachineOperatorComponent>()) return "already operating a machine";
        var m = machine.Get<MachineComponent>();
        if (m.Exclusive && m.Operator != Entity.Null && m.Operator.IsAlive() && m.Operator != character) return "in use";
        return null;
    }

    /// <summary>Starts operating. Returns false (and the reason) when the rules refuse.</summary>
    public static bool TryEnter(World world, Entity character, Entity machine, out string reason)
    {
        reason = WhyNot(world, character, machine) ?? string.Empty;
        if (reason.Length > 0) return false;
        world.Add(character, new MachineOperatorComponent { Machine = machine });
        machine.Get<MachineComponent>().Operator = character;
        Raise(machine, character, entered: true);
        return true;
    }

    /// <summary>Stops operating (does nothing if the character is not operating anything).</summary>
    public static void Exit(World world, Entity character)
    {
        if (!character.IsAlive() || !character.Has<MachineOperatorComponent>()) return;
        var machine = character.Get<MachineOperatorComponent>().Machine;
        MachineCursor.Release(ref character.Get<MachineOperatorComponent>());
        MachineCursor.ReleaseHeld(ref character.Get<MachineOperatorComponent>());
        Pedals.LetGo(ref character.Get<MachineOperatorComponent>());
        world.Remove<MachineOperatorComponent>(character);
        if (character.Has<CombatMovementComponent>())
        {
            ref var intent = ref character.Get<CombatMovementComponent>().Intent;
            (intent.Stoop, intent.FaceLook) = (0f, false);
            character.Get<CombatMovementComponent>().WorkLean = Vector2.Zero;
        }
        if (machine.IsAlive() && machine.Has<MachineComponent>())
        {
            ref var m = ref machine.Get<MachineComponent>();
            if (m.Operator == character) m.Operator = Entity.Null;
            Raise(machine, character, entered: false);
        }
    }

    /// <summary>The operator must stop: the machine is gone, they died, went limp, or walked (or were knocked) out of range.</summary>
    public static bool MustStop(Entity character)
    {
        if (!character.Has<MachineOperatorComponent>()) return false;
        var machine = character.Get<MachineOperatorComponent>().Machine;
        if (!machine.IsAlive() || !machine.Has<MachineComponent>()) return true;
        if (character.Has<DeadComponent>() || IsRagdolled(character) || CarFixtureSystem.TornOff(machine)) return true;
        return TooFar(character, machine);
    }

    private static bool IsRagdolled(Entity character) =>
        character.Has<RagdollComponent>() && character.Get<RagdollComponent>().Mode is not RagdollMode.Animated;

    /// <summary>How far (m) over or under the panel the feet can be: anyone who floats may be upside down.</summary>
    private const float Above = 3f;

    private static bool TooFar(Entity character, Entity machine)
    {
        if (!character.Has<TransformComponent>() || !machine.Has<TransformComponent>()) return true;
        var m = machine.Get<MachineComponent>();
        var at = PickPoint(machine.Get<TransformComponent>(), in m);
        // Measured on the machine's own ground plane: the pick point is at panel height, the character's origin at its feet.
        var up = Vector3.Transform(Vector3.UnitY, machine.Get<TransformComponent>().Rotation);
        var d = (character.Get<TransformComponent>().Position - at).ToFloat();
        float over = Vector3.Dot(d, up);
        return MathF.Abs(over) > Above || (d - up * over).Length() > m.InteractRange;
    }

    private static void Raise(Entity machine, Entity character, bool entered)
    {
        var ev = new MachineOperatedEvent { Operator = character, Entered = entered };
        EventBus.Raise(machine, ref ev);
    }
}
