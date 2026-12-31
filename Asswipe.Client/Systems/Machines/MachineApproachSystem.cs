using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Machines;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Brings a character up to a machine and has it start operating it, or working on its board, as soon as that is in reach
/// from the front; <see cref="MachineStationSystem"/> takes it the rest of the way and keeps it there. It walks by writing the move intent, as the
/// keys do, so a server sees ordinary input. A move key, a jump or a roll calls it off. Someone held in place starts from
/// where they are, or not at all.
/// </summary>
public sealed partial class MachineApproachSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // after CombatInputSystem has read the keys, before NetworkPlayerSystem sends them

    /// <summary>Farthest a machine can be to walk to it (m).</summary>
    public const float Farthest = 12f;
    /// <summary>This near its place (m), with nothing in between, it can start.</summary>
    private const float Near = 1f;
    /// <summary>Getting no nearer for this long (s) means something is in the way.</summary>
    private const float GiveUp = 1f, FloatGiveUp = 3f;
    /// <summary>It slows down over the last of the way, and does not run there (m).</summary>
    private const float SlowWithin = 0.6f, WalkWithin = 2.5f;

    private static readonly QueryDescription Walkers = new QueryDescription().WithAll<MachineApproachComponent>();
    [Dependency] private MachineStationSystem _stations = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    private readonly List<Entity> _scratch = new();

    /// <summary>Sets off for a machine, or for its board bay. Returns false (and the reason) when it can't be used or is too far.</summary>
    public bool Begin(Entity character, Entity machine, bool board, out string reason)
    {
        Stop(character);
        if (!character.Has<CombatMovementComponent>() || character.Has<HeldInPlaceComponent>()) return Start(character, machine, board, false, out reason);
        reason = Refusal(character, machine, board) ?? string.Empty;
        if (reason.Length == 0)
        {
            var here = character.Get<TransformComponent>().Position;
            var there = machine.Get<TransformComponent>().Position;
            int fromSlot = _spaces.SlotAt(here), toSlot = _spaces.SlotAt(there);
            if (fromSlot != toSlot && !_ships.Between(fromSlot, toSlot, out _)) reason = "too far";
            else
            {
                var fromInMachine = _ships.SameSide(here, there);
                if (MachineStand.Way(Core.World, machine, fromInMachine, board: board).Left > (Floats(character) ? FloatMovementSystem.StationReach : Farthest))
                    reason = "too far";
            }
        }
        if (reason.Length > 0) return false;
        AddComponent(character, new MachineApproachComponent { Machine = machine, Board = board });
        return true;
    }

    private static bool Floats(Entity e) => e.Get<CombatMovementComponent>().Mode == MovementMode.Float;

    private static string? Refusal(Entity character, Entity machine, bool board) => !board ? MachineInteraction.Refusal(character, machine)
        : machine.IsAlive() && machine.Has<BoardBayComponent>() ? null : "no board";

    /// <summary>Starts operating the machine, or working on its board, from where the character is.</summary>
    private bool Start(Entity character, Entity machine, bool board, bool keysUp, out string reason)
    {
        if (!board) return MachineInteraction.TryEnter(Core.World, character, machine, out reason);
        reason = Refusal(character, machine, board) ?? (BoardToolSystem.InReach(character, machine, Vector2.Zero) ? "" : "too far");
        if (reason.Length > 0) return false;
        AddComponent(character, new BoardWorkerComponent { Machine = machine, KeysUp = keysUp });
        return true;
    }

    public void Stop(Entity character)
    {
        if (character.IsAlive() && character.Has<MachineApproachComponent>()) RemoveComponent<MachineApproachComponent>(character);
    }

    [Event]
    public void OnAltClick(Entity<MachineComponent> ent, ref AltClickEvent ev)
    {
        if (ev.Handled || ev.LooseDrag) return;
        ev.Handled = true;
        if (!ev.Click) { ev.Result = string.Empty; return; }
        bool ok = Begin(ev.Actor, ent.Owner, ev.BoardBay, out var reason);
        ev.Result = ok ? (ev.BoardBay ? "   going to it" : "   walking to it") : $"   {reason}";
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Walkers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (!Walk(e, deltaTime)) Stop(e);
    }

    private bool Walk(Entity e, float dt)
    {
        ref var approach = ref e.Get<MachineApproachComponent>();
        ref var move = ref e.Get<CombatMovementComponent>();
        var machine = approach.Machine;
        bool board = approach.Board;
        if (Refusal(e, machine, board) != null || e.Has<HeldInPlaceComponent>() || !ActRules.CanAct(e)) return false;

        bool keys = move.Intent.Move != Vector2.Zero;
        if (move.Intent.Jump || move.Intent.Roll || keys && approach.KeysUp) return false;
        approach.KeysUp |= !keys;

        var here = e.Get<TransformComponent>().Position;
        var machinePos = machine.Get<TransformComponent>().Position;
        bool sameSpace = _spaces.SlotAt(here) == _spaces.SlotAt(machinePos);
        var fromInMachine = sameSpace ? here : _ships.SameSide(here, machinePos);
        var (nextInMachine, left) = MachineStand.Way(Core.World, machine, fromInMachine, approach.Avoid, board);
        var next = sameSpace ? nextInMachine : _ships.SameSide(nextInMachine, here);
        if (sameSpace && left < Near && nextInMachine == MachineStand.Spot(Core.World, machine, board).At && Start(e, machine, board, approach.KeysUp, out _))
        {
            e.Get<CombatMovementComponent>().Intent.Move = Vector2.Zero;
            return false;
        }
        approach.Stuck += dt;
        if (left < approach.Nearest - 0.03f) (approach.Nearest, approach.Stuck) = (left, 0f);
        if (Floats(e))
        {
            // Hands along the machine bring it there.
            move.Intent.Move = Vector2.Zero;
            bool stuck = approach.Stuck > FloatGiveUp;
            _stations.Take(e, machine, board);
            return !stuck;
        }
        if (approach.Stuck > GiveUp && approach.Avoid == 0)
        {
            // Something beside the machine: round by its other side.
            var t = machine.Get<TransformComponent>();
            float side = Vector3.Transform((fromInMachine - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation)).X;
            (approach.Avoid, approach.Nearest, approach.Stuck) = (side < 0f ? -1 : 1, float.MaxValue, 0f);
            return true;
        }
        if (approach.Stuck > GiveUp)
        {
            // Stopped short, it can still be worked from here if it is in reach.
            move.Intent.Move = Vector2.Zero;
            Start(e, machine, board, approach.KeysUp, out _);
            return false;
        }

        move.Intent.Move = CombatMovementSystem.IntentToward(e, in move, (next - here).ToFloat()) * Math.Clamp(left / SlowWithin, 0.2f, 1f);
        move.Intent.Run &= left > WalkWithin;
        return true;
    }
}
