using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Systems.Spills;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Sends everyone the same mess: all of it when a grid comes into view or a player joins, then what changes. Takes in what
/// players say their bodies spilled, never more than a body holds.
/// </summary>
public sealed class SpillServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private SpillSystem _spills = default!;

    /// <summary>Patches in one message.</summary>
    private const int Batch = 200;
    /// <summary>The open world's number.</summary>
    private const uint World = 0;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 103;

    private readonly Dictionary<ClientSession, HashSet<uint>> _has = new();
    private readonly Dictionary<ClientSession, SpillBudget> _budgets = new();
    private float _waiting;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<BodySpillMessage>(OnBodySpill);

    public override void Update(float deltaTime)
    {
        foreach (var budget in _budgets.Values) budget.Refill(deltaTime * _spills.Rules.BodyRefill);
        if ((_waiting += deltaTime) < _spills.Rules.TellSeconds) return;
        _waiting = 0f;

        var sessions = _net.ActiveSessions.Where(s => s.PlayerEntity != Entity.Null).ToList();
        foreach (var gone in _has.Keys.Except(sessions).ToList()) { _has.Remove(gone); _budgets.Remove(gone); }
        var all = _spills.All().Select(m => (Id: m.Grid == Entity.Null ? World : GetNetEntity(m.Grid).Id, Map: (SpillMap?)m.Map)).ToList();
        if (_spills.Open == null) all.Add((World, null)); // so a clean new map is heard of too
        foreach (var (id, map) in all)
        {
            var (changed, dried) = map?.TakeChanges() ?? ([], []);
            var news = changed.Select(Look).Concat(dried.Select(p => new SpillLook(p, default, default, Vector3.UnitY, []))).ToList();
            foreach (var session in sessions)
            {
                if (!_has.TryGetValue(session, out var has)) _has[session] = has = new();
                if (id != World && !session.VisibleEntities.Contains(id)) has.Remove(id);
                else if (has.Add(id)) Send(session, id, map?.Patches.Select(Look).ToList() ?? [], all: true);
                else if (news.Count > 0) Send(session, id, news, all: false);
            }
        }
    }

    private static SpillLook Look(SpillPatch p) => new(p.Id, p.Cell, p.At, p.Normal, p.Holds.Litres.Select(l => (l.Key, (float)l.Value)).ToArray());

    private void Send(ClientSession session, uint grid, List<SpillLook> patches, bool all)
    {
        for (int from = 0; from == 0 || from < patches.Count; from += Batch)
            Core.NetworkMessageManager.SendMessage(session.Peer,
                new SpillMessage { GridNetId = grid, All = all && from == 0, Patches = patches.Skip(from).Take(Batch).ToArray() }, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>The next map starts clean. Its patches are all sent again.</summary>
    [Event]
    public void OnMapLoaded(ref MapLoadedEvent ev)
    {
        foreach (var has in _has.Values) has.Clear();
    }

    private void OnBodySpill(NetPeer? peer, BodySpillMessage message)
    {
        var session = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer);
        var body = session?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(body) || GetNetEntity(body).Id != message.BodyNetId || !body.Has<TransformComponent>() || !body.Has<FluidContainersComponent>()) return;
        if (!_budgets.TryGetValue(session!, out var budget) || budget.Body != body)
            _budgets[session!] = budget = new SpillBudget(body, body.Get<FluidContainersComponent>().Containers.Sum(c => c.Contents.Values.Sum()));

        var at = body.Get<TransformComponent>().Position;
        foreach (var (point, normal, fluid, litres) in message.Drops)
        {
            if (!((point - at).Length <= _spills.Rules.ReportReach) || !float.IsFinite(normal.LengthSquared())) continue;
            if (_spills.SupportsPuddles(point) && budget.Take(litres) is > 0f and var allowed) _spills.Pour(point, normal, fluid, allowed);
        }
    }
}
