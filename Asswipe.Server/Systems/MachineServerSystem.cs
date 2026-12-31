using System.Diagnostics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;

namespace Asswipe.Server.Systems;

/// <summary>
/// The server's machines: applies clients' <see cref="MachineInputMessage"/>s through <see cref="MachineAuthority"/>, and
/// publishes who is doing what (<see cref="MachineUseComponent"/>) and the control values (<see cref="MachineStateComponent"/>).
/// </summary>
public sealed class MachineServerSystem : EntitySystem
{
    [Dependency] private NetworkDirtyManager _dirty = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private ServerEntityManager _entities = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 101;

    /// <summary>World state is unreliable: a machine's values are resent this long after they last changed (s).</summary>
    private const double Resend = 1.0;

    private static readonly QueryDescription Users = new QueryDescription().WithAll<ReplicatedTag, MachineUseComponent>();
    private static readonly QueryDescription Operators = new QueryDescription().WithAll<ReplicatedTag, MachineOperatorComponent>();
    private static readonly QueryDescription Machines = new QueryDescription().WithAll<ReplicatedTag, MachineComponent>();
    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();

    private readonly MachineAuthority _authority = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<Entity, double> _changed = new();
    private readonly Dictionary<Entity, (int Version, double At)> _shown = new();

    /// <summary>A sold item is streamed to clients like any other entity.</summary>
    [Event]
    private void OnVended(ref ItemVendedEvent ev) => _entities.RegisterReplicated(ev.Item);

    public void Receive(Entity character, in MachineInputMessage msg)
    {
        Entity machine = Entity.Null;
        if (msg.MachineNetId != 0 && _registry.TryGetEntity(new NetEntity(msg.MachineNetId), out var found) &&
            found.IsAlive() && found.Has<MachineComponent>())
            machine = found;
        _authority.Apply(Core.World, character, machine, msg, _clock.Elapsed.TotalSeconds);
        if (!character.Has<MachineUseComponent>()) AddComponent(character, new MachineUseComponent());
        character.Get<MachineUseComponent>().Ack = msg.Sequence;
    }

    public override void Update(float deltaTime)
    {
        if (!_dirty.IsServer) return;
        double now = _clock.Elapsed.TotalSeconds;
        _authority.Tick(Core.World, now);
        PublishUsers();
        PublishMachines(now);
    }

    private void PublishUsers()
    {
        _scratch.Clear();
        Core.World.Query(in Operators, (Entity e) => { if (!e.Has<MachineUseComponent>()) _scratch.Add(e); });
        foreach (var e in _scratch) AddComponent(e, new MachineUseComponent());

        Core.World.Query(in Users, (Entity e) =>
        {
            ref var use = ref e.Get<MachineUseComponent>();
            var op = e.Has<MachineOperatorComponent>() ? e.Get<MachineOperatorComponent>() : new MachineOperatorComponent();
            var machine = MachineInteraction.Operating(Core.World, e);
            use.MachineNetId = machine != Entity.Null && _registry.TryGetNetId(machine, out var id) ? id.Id : 0;
            use.Grab = MachineControls.IndexOf(op.Grab);
            use.Hover = MachineControls.IndexOf(op.Hover);
            use.Held = MachineControls.IndexOf(op.Held);
            use.Foot = MachineControls.IndexOf(op.Foot);
            use.Cursor = op.Cursor;
            _dirty.MarkDirty<MachineUseComponent>(e);
        });
    }

    private void PublishMachines(double now)
    {
        _scratch.Clear();
        Core.World.Query(in Machines, (Entity e) => _scratch.Add(e));
        foreach (var machine in _scratch)
        {
            if (machine.Has<MachineIndicatorStateComponent>())
            {
                int version = machine.Get<MachineIndicatorStateComponent>().Version;
                if (!_shown.TryGetValue(machine, out var last) || last.Version != version) _shown[machine] = last = (version, now);
                if (now - last.At < Resend) _dirty.MarkDirty<MachineIndicatorStateComponent>(machine);
            }

            int count = machine.Get<MachineComponent>().Controls?.Count ?? 0;
            if (count == 0) continue;
            if (!machine.Has<MachineStateComponent>())
                AddComponent(machine, new MachineStateComponent { Values = new List<float>(new float[count]) });
            var values = machine.Get<MachineStateComponent>().Values;
            while (values.Count < count) values.Add(0f); // people fit new ones
            Core.World.Query(in Controls, (Entity e) =>
            {
                var c = e.Get<MachineControlComponent>();
                if (c.Machine != machine || c.Index >= values.Count || MathF.Abs(values[c.Index] - c.Value) < 1e-4f) return;
                values[c.Index] = c.Value;
                _changed[machine] = now;
            });
            if (_changed.TryGetValue(machine, out double at) && now - at < Resend) _dirty.MarkDirty<MachineStateComponent>(machine);
        }
    }
}
