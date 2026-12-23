using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Has bodies use up the rooms they are in, and tells each player what its character breathes. A player's client says how hard
/// its body breathes; more than its lungs could ever take is not believed. A body nobody plays breathes as if at rest.
/// </summary>
public sealed class BreathServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private RoomAirSystem _rooms = default!;

    private static readonly QueryDescription Breathers = new QueryDescription().WithAll<BreathingComponent, BodyComponent>().WithNone<DeadComponent>();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<ClientSession, AirMessage> _told = new();

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<BreathMessage>(OnBreath);

    private void OnBreath(NetPeer? peer, BreathMessage message)
    {
        var body = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(body) || !body.Has<BreathingComponent>() || GetNetEntity(body).Id != message.BodyNetId) return;
        body.Get<BreathingComponent>().Wants = float.IsFinite(message.Wants) ? message.Wants : 0f;
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Breathers, (Entity e, ref BreathingComponent b) =>
        {
            b.Timer += deltaTime;
            if (b.Timer >= b.Interval) _scratch.Add(e);
        });
        if (_scratch.Count == 0) return;

        var sessions = _net.ActiveSessions.ToList();
        foreach (var gone in _told.Keys.Except(sessions).ToList()) _told.Remove(gone);
        foreach (var body in _scratch)
        {
            ref var b = ref body.Get<BreathingComponent>();
            float seconds = MathF.Min(b.Timer, 2f * b.Interval);
            b.Timer = 0f;
            var head = Breath.HeadOf(body, b);
            Air air = _air.AirAt(head);
            var lungs = LungsOf(body);
            var session = sessions.FirstOrDefault(s => s.PlayerEntity == body);
            if (session == null && lungs.Count > 0) b.Wants = lungs[0].Kind.RestUse;
            float wants = Math.Clamp(b.Wants, 0f, Breath.Most(lungs));
            var tank = WornGear.Tank(Core.World, body);
            if (tank != Entity.Null)
            {
                WornGear.Use(Core.World, body, tank, tank.Get<AirTankComponent>().Gives(air), lungs, wants, seconds, _rooms.Settings.BreathScale);
                Dirty<AirTankComponent>(tank);
            }
            else if (_rooms.ZoneAt(head.ToFloat()) is { } zone && Breath.In(zone, air, lungs, wants, seconds, _rooms.Settings.BreathScale) > 0.0)
                zone.Gas.Warm(b.GivesHeat * seconds);
            if (session != null) Tell(session, new AirMessage { BodyNetId = GetNetEntity(body).Id, Air = air });
        }
    }

    private void Tell(ClientSession session, AirMessage now)
    {
        if (_told.TryGetValue(session, out var before) && before.BodyNetId == now.BodyNetId && !Differ(before.Air, now.Air)) return;
        _told[session] = now;
        Core.NetworkMessageManager.SendMessage(session.Peer, now, DeliveryMethod.ReliableOrdered);
    }

    private bool Differ(Air a, Air b)
    {
        if (a.IsVacuum != b.IsVacuum) return true;
        var gases = (a.Gases?.Keys ?? []).Union(b.Gases?.Keys ?? []);
        return gases.Any(gas => MathF.Abs(a.PressureOf(gas) - b.PressureOf(gas)) >= _rooms.Settings.TellStep);
    }

    /// <summary>The lungs in the body's plan. The server has no organs, so it can't know how hurt they are: that is in the report.</summary>
    private List<Lung> LungsOf(Entity body)
    {
        var lungs = new List<Lung>();
        foreach (var organ in body.Get<BodyComponent>().Organs)
            if (organ.Kind == OrganKind.Lung && Proto.TryIndex<LungPrototype>(organ.Lung) is { } kind) lungs.Add(new Lung(kind, 1f));
        return lungs;
    }
}
