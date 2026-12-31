using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// The client half of machines on a server. The local operator is predicted here and its state sent up
/// (<see cref="MachineInputMessage"/>); other characters and the controls nobody here is holding follow the server.
/// </summary>
public sealed class MachineNetworkSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -56; // after MachineCursorSystem and CarInputSystem have moved the controls

    /// <summary>Seconds between messages while something is moving.</summary>
    private const double SendEvery = 1.0 / 30.0;
    /// <summary>After letting go, our value stands this long before the server's replaces it (s): the round trip.</summary>
    private const double Settle = 0.4;

    private static readonly QueryDescription Users = new QueryDescription().WithAll<MachineUseComponent, ReplicatedTag>();
    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();

    private MachineInputMessage _sent = new();
    private uint _sequence, _entered;
    private double _time, _sentAt;
    private readonly Dictionary<Entity, double> _held = new();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _time += deltaTime;
        if (!_network.IsConnected)
        {
            _sent = new MachineInputMessage();
            _sequence = _entered = 0;
            _held.Clear();
            return;
        }
        var local = LocalPlayer();
        if (local != Entity.Null) Send(local);
        FollowCharacters(local);
        FollowControls(local);
    }

    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, ReplicatedTag>();

    private Entity LocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e) => { if (e.Get<CombatMovementComponent>().PlayerControlled) found = e; });
        return found;
    }

    private void Send(Entity player)
    {
        var peer = _network.Connection.ServerPeer;
        if (peer == null) return;
        var msg = new MachineInputMessage();
        var machine = MachineInteraction.Operating(Core.World, player);
        if (machine != Entity.Null && machine.Has<NetworkIdComponent>())
        {
            var op = player.Get<MachineOperatorComponent>();
            msg.MachineNetId = machine.Get<NetworkIdComponent>().NetId.Id;
            msg.Grab = MachineControls.IndexOf(op.Grab);
            msg.Hover = MachineControls.IndexOf(op.Hover);
            if (msg.Grab >= 0) msg.Target = op.Grab.Get<MachineControlComponent>().Target;
            msg.Held = MachineControls.IndexOf(op.Held);
            if (msg.Held >= 0) msg.HeldTarget = op.Held.Get<MachineControlComponent>().Target;
            msg.Foot = MachineControls.IndexOf(op.Foot);
            msg.Away = op.Away;
            (msg.CursorU, msg.CursorV) = (op.Cursor.X, op.Cursor.Y);
        }

        // Entering, leaving, taking and letting go go at once; movement is paced.
        bool edge = msg.MachineNetId != _sent.MachineNetId || msg.Grab != _sent.Grab || msg.Held != _sent.Held || msg.Foot != _sent.Foot || msg.Away != _sent.Away;
        bool moved = msg.Hover != _sent.Hover || msg.Target != _sent.Target || msg.CursorU != _sent.CursorU || msg.CursorV != _sent.CursorV;
        if (!edge && !((moved || msg.Grab >= 0 || msg.Held >= 0 || msg.Foot >= 0) && _time - _sentAt >= SendEvery)) return;

        msg.Sequence = ++_sequence;
        if (msg.MachineNetId != 0 && msg.MachineNetId != _sent.MachineNetId) _entered = msg.Sequence;
        _sent = msg;
        _sentAt = _time;
        Core.NetworkMessageManager.SendMessage(peer, msg, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>Puts other characters at their machines, and takes ours off one the server refused or released.</summary>
    private void FollowCharacters(Entity local)
    {
        _scratch.Clear();
        Core.World.Query(in Users, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var use = e.Get<MachineUseComponent>();
            if (e == local)
            {
                if (use.MachineNetId == 0 && _entered != 0 && use.Ack >= _entered) MachineInteraction.Exit(Core.World, e);
                continue;
            }

            Entity machine = Entity.Null;
            if (use.MachineNetId != 0 && Core.NetworkEntityRegistry.TryGetEntity(new(use.MachineNetId), out var found) &&
                found.IsAlive() && found.Has<MachineComponent>())
                machine = found;
            var current = MachineInteraction.Operating(Core.World, e);
            if (current != machine && current != Entity.Null) MachineInteraction.Exit(Core.World, e);
            if (machine == Entity.Null) continue;
            if (current != machine)
            {
                AddComponent(e, new MachineOperatorComponent { Machine = machine });
                machine.Get<MachineComponent>().Operator = e;
            }
            ref var op = ref e.Get<MachineOperatorComponent>();
            op.Cursor = use.Cursor;
            op.Grab = MachineControls.Find(Core.World, machine, use.Grab);
            op.Hover = MachineControls.Find(Core.World, machine, use.Hover);
            op.Held = MachineControls.Find(Core.World, machine, use.Held);
            op.Foot = MachineControls.Find(Core.World, machine, use.Foot);
        }
    }

    private void FollowControls(Entity local)
    {
        var op = local != Entity.Null && local.Has<MachineOperatorComponent>() ? local.Get<MachineOperatorComponent>() : new MachineOperatorComponent();
        var (mine, other, foot) = (op.Grab, op.Held, op.Foot);
        if (mine != Entity.Null) _held[mine] = _time;
        if (other != Entity.Null) _held[other] = _time;
        if (foot != Entity.Null) _held[foot] = _time;

        Core.World.Query(in Controls, (Entity e) =>
        {
            ref var c = ref e.Get<MachineControlComponent>();
            if (e == mine || e == other || e == foot || !c.Machine.IsAlive() || !c.Machine.Has<MachineStateComponent>()) return;
            if (_held.TryGetValue(e, out double at) && _time - at < Settle) return;
            var values = c.Machine.Get<MachineStateComponent>().Values;
            if (values == null || c.Index >= values.Count || !float.IsFinite(values[c.Index])) return;
            MachineJoint.Initialize(ref c);
            c.Value = values[c.Index];
            c.Velocity = 0f;
        });
    }
}
