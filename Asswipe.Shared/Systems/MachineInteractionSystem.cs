using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Machines;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems;

/// <summary>
/// While a character operates a machine it turns to face the panel, keeps its place there (<see cref="MachineStationSystem"/>) and its hands and feet are on the machine: movement and combat intents are cleared
/// (after the input systems at Main / -75 wrote them, before combat reads them), and the operator is released when they die,
/// go limp or leave the machine's range. Also frees machines whose operator was removed from the world.
/// </summary>
public sealed class MachineInteractionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74;

    private static readonly QueryDescription Operators = new QueryDescription().WithAll<MachineOperatorComponent>();
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent>();
    [Dependency] private MachineStationSystem _stations = default!;
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Operators, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!e.IsAlive()) continue;
            if (MachineInteraction.MustStop(e)) { MachineInteraction.Exit(Core.World, e); continue; }
            Hold(e);
            // In a seat the character stays as it sits.
            if (e.Has<HeldInPlaceComponent>()) continue;
            Face(e, deltaTime);
            var machine = e.Get<MachineOperatorComponent>().Machine;
            _stations.Keep(e, machine, false, deltaTime);
            if (!e.Has<CombatMovementComponent>()) continue;
            ref var move = ref e.Get<CombatMovementComponent>();
            ref var intent = ref move.Intent;
            intent.FaceLook = !e.Get<MachineOperatorComponent>().Away;
            intent.Stoop = WorkStance.StoopFor(e, MachineInteraction.PickPoint(machine.Get<TransformComponent>(), machine.Get<MachineComponent>()));
            move.WorkLean = LeanTo(e, machine, intent.Stoop);
        }

        _scratch.Clear();
        Core.World.Query(in Machines, (Entity e) =>
        {
            var op = e.Get<MachineComponent>().Operator;
            if (op != Entity.Null && (!op.IsAlive() || !op.Has<MachineOperatorComponent>())) _scratch.Add(e);
        });
        foreach (var e in _scratch) e.Get<MachineComponent>().Operator = Entity.Null;
    }

    /// <summary>The lean toward the control in hand or under the cursor, or else toward the cursor.</summary>
    private static Vector2 LeanTo(Entity e, Entity machine, float stoop)
    {
        var op = e.Get<MachineOperatorComponent>();
        var t = machine.Get<TransformComponent>();
        var control = op.Grab != Entity.Null ? op.Grab : op.Hover;
        bool reaches = control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>();
        var at = reaches && control.Get<MachineControlComponent>() is var c
            ? MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, c.Value))
            : MachineCursor.SurfacePoint(in t, machine.Get<MachineComponent>(), op.Cursor);
        var body = e.Get<TransformComponent>();
        var to = Vector3.Transform((at - body.Position).ToFloat(), Quaternion.Inverse(body.Rotation));
        float shoulders = e.Has<CharacterRigComponent>() ? e.Get<CharacterRigComponent>().ShoulderHeight : WorkStance.Shoulders;
        return WorkStance.Lean(to, shoulders - stoop * WorkStance.Drop, reaches ? WorkStance.MostLean : WorkStance.IdleLean);
    }

    /// <summary>How fast the operator turns to the panel (degrees per second).</summary>
    private const float TurnRate = 360f;
    /// <summary>Where the operator looks from (m over the feet).</summary>
    private const float EyeHeight = 1.6f;

    /// <summary>Turns the operator's body and look to the machine.</summary>
    private void Face(Entity e, float dt)
    {
        var machine = e.Get<MachineOperatorComponent>().Machine;
        var t = machine.Get<TransformComponent>();
        Face(e, MachineInteraction.PickPoint(in t, machine.Get<MachineComponent>()), MachineStand.Spot(Core.World, machine).Front, dt, !e.Get<MachineOperatorComponent>().Away);
    }

    /// <summary>Turns a character's body, and its <paramref name="look"/> too, to a point on something that faces <paramref name="front"/>.</summary>
    public static void Face(Entity e, Vector3D<double> point, Vector3 front, float dt, bool look = true)
    {
        if (!e.Has<CombatMovementComponent>() || !e.Has<TransformComponent>()) return;
        ref var move = ref e.Get<CombatMovementComponent>();
        if (!move.Initialized || move.Mode == MovementMode.Float) return; // floating, the whole body turns
        var up = CombatMovementSystem.UpOf(e);
        var to = (point - e.Get<TransformComponent>().Position).ToFloat() - up * EyeHeight;
        float height = Vector3.Dot(to, up), away = (to - up * height).Length();
        if (away < 0.05f) return;

        // Standing at its place it looks straight at the machine; stopped short of it, toward the panel.
        bool before = Vector3.Dot(to - up * height, -front) > 0.8f * away;
        float step = TurnRate * MathF.PI / 180f * dt;
        float yaw = CombatMovementSystem.YawOf(up, before ? -front : to);
        float Toward(float from, float turn) => LaneMath.WrapAngle(from + Math.Clamp(LaneMath.WrapAngle(turn - from), -step, step));
        move.Yaw = Toward(move.Yaw, yaw);
        if (!look || !e.Has<AimComponent>()) return;
        ref var aim = ref e.Get<AimComponent>();
        aim.Yaw = Toward(aim.Yaw, yaw);
        aim.Pitch += Math.Clamp(MathF.Atan2(height, away) - aim.Pitch, -step, step);
    }

    /// <summary>Working at a machine: no walking, no swinging, no guard.</summary>
    public static void Hold(Entity e)
    {
        if (e.Has<CombatMovementComponent>())
        {
            ref var i = ref e.Get<CombatMovementComponent>().Intent;
            i.Move = default; i.Run = false; i.Jump = false; i.Duck = false; i.Roll = false; i.Grip = false; i.Stoop = 0f; i.FaceLook = false;
        }
        if (e.Has<CombatActionComponent>())
        {
            ref var c = ref e.Get<CombatActionComponent>().Intent;
            c.Attack = false; c.AttackHeld = false; c.Heavy = false; c.Throw = false; c.Block = false; c.Reload = false; c.Grab = false;
            c.SwapTo = null; c.SwapStep = 0;
        }
    }
}
