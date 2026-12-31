using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// Keeps whoever uses a machine at their place in front of it. On the ground they walk back when they are pushed off it.
/// Floating, <see cref="FloatMovementSystem"/> brings them there and turns them upright to the machine.
/// </summary>
public sealed class MachineStationSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -71; // after whatever keeps a character at a machine has run

    /// <summary>Pushed this far (m) off its place it goes back, until it is this near.</summary>
    private const float Off = 0.2f, Back = 0.06f;
    /// <summary>Getting no nearer for this long (s) means something is in the way.</summary>
    private const float GiveUp = 1f;
    private const float SlowWithin = 0.6f;

    private static readonly QueryDescription Stations = new QueryDescription().WithAll<MachineStationComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Stations, (Entity e, ref MachineStationComponent s) =>
        {
            if (!s.Asked && !e.Has<MachineOperatorComponent>() && !e.Has<BoardWorkerComponent>() && !e.Has<MachineApproachComponent>()) _scratch.Add(e);
        });
        foreach (var e in _scratch) RemoveComponent<MachineStationComponent>(e);
    }

    /// <summary>Gives a character its place at a machine.</summary>
    public void Take(Entity e, Entity machine, bool board, bool asked = false)
    {
        if (e.Has<MachineStationComponent>() && e.Get<MachineStationComponent>() is var had && had.Machine == machine && had.Board == board) return;
        AddComponent(e, new MachineStationComponent { Machine = machine, Board = board, Asked = asked });
    }

    /// <summary>What a client says about its own character. It only matters to one that floats, near the machine.</summary>
    public void Asked(Entity e, Entity machine, bool board)
    {
        if (e.Has<MachineOperatorComponent>()) return;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<MachineComponent>() && machine.Has<TransformComponent>() && (!board || machine.Has<BoardBayComponent>()))
            Take(e, machine, board, asked: true);
        else if (e.Has<MachineStationComponent>()) RemoveComponent<MachineStationComponent>(e);
    }

    /// <summary>Each frame at a machine, after the move intent was cleared: walks back to the place when off it.</summary>
    public void Keep(Entity e, Entity machine, bool board, float dt)
    {
        if (!e.Has<CombatMovementComponent>() || !e.Has<TransformComponent>()) return;
        Take(e, machine, board);
        ref var move = ref e.Get<CombatMovementComponent>();
        if (!move.Grounded || move.Mode == MovementMode.Float) return;

        ref var station = ref e.Get<MachineStationComponent>();
        var t = machine.Get<TransformComponent>();
        var here = e.Get<TransformComponent>().Position;
        var place = station.Instead is { } local ? t.Position + Vector3.Transform(local, t.Rotation).ToDouble() : MachineStand.Spot(Core.World, machine, board).At;
        Vector3 way = (place - here).ToFloat(), up = CombatMovementSystem.UpOf(e);
        float left = (way - up * Vector3.Dot(way, up)).Length();
        if (left < (station.Returning ? Back : Off)) { station.Returning = false; return; }
        if (!station.Returning) (station.Returning, station.Nearest, station.Stuck) = (true, float.MaxValue, 0f);

        station.Stuck += dt;
        if (left < station.Nearest - 0.03f) (station.Nearest, station.Stuck) = (left, 0f);
        if (station.Stuck > GiveUp)
        {
            station.Returning = false;
            station.Instead = Vector3.Transform((here - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
            return;
        }
        move.Intent.Move = CombatMovementSystem.IntentToward(e, in move, way) * Math.Clamp(left / SlowWithin, 0.2f, 1f);
    }
}
