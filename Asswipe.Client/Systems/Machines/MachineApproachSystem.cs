using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Walks a character up to a machine and has it start operating it there, or working on its board. It walks by writing the move intent, as the
/// keys do, so a server sees ordinary input. A move key, a jump or a roll calls it off. Someone held in place starts from
/// where they are, or not at all.
/// </summary>
public sealed class MachineApproachSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // after CombatInputSystem has read the keys, before NetworkPlayerSystem sends them

    /// <summary>Farthest a machine can be to walk to it (m).</summary>
    public const float Farthest = 12f;
    /// <summary>Close enough to the spot (m).</summary>
    private const float Arrived = 0.1f;
    /// <summary>Getting no nearer for this long (s) means something is in the way.</summary>
    private const float GiveUp = 1f;
    /// <summary>It slows down over the last of the way, and does not run there (m).</summary>
    private const float SlowWithin = 0.6f, WalkWithin = 2.5f;

    private static readonly QueryDescription Walkers = new QueryDescription().WithAll<MachineApproachComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>Sets off for a machine, or for its board bay. Returns false (and the reason) when it can't be used or is too far.</summary>
    public bool Begin(Entity character, Entity machine, bool board, out string reason)
    {
        Stop(character);
        if (!character.Has<CombatMovementComponent>() || character.Has<HeldInPlaceComponent>()) return Start(character, machine, board, false, out reason);
        reason = Refusal(character, machine, board) ?? string.Empty;
        if (reason.Length == 0 && MachineStand.Way(Core.World, machine, character.Get<TransformComponent>().Position, board: board).Left > Farthest) reason = "too far";
        if (reason.Length > 0) return false;
        AddComponent(character, new MachineApproachComponent { Machine = machine, Board = board });
        return true;
    }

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
        var (next, left) = MachineStand.Way(Core.World, machine, here, approach.Avoid, board);
        approach.Stuck += dt;
        if (left < approach.Nearest - 0.03f) (approach.Nearest, approach.Stuck) = (left, 0f);
        if (approach.Stuck > GiveUp && approach.Avoid == 0)
        {
            // Something beside the machine: round by its other side.
            var t = machine.Get<TransformComponent>();
            float side = Vector3.Transform((here - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation)).X;
            (approach.Avoid, approach.Nearest, approach.Stuck) = (side < 0f ? -1 : 1, float.MaxValue, 0f);
            return true;
        }
        if (left <= Arrived || approach.Stuck > GiveUp)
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
