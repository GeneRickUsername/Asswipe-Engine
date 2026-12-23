using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Body;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>Keeps the tears in what players wear, as their clients report them. A player can only tear its own.</summary>
public sealed class GearTearServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<GearTornMessage>(OnTorn);

    private void OnTorn(NetPeer? peer, GearTornMessage message)
    {
        var body = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(body) || GetNetEntity(body).Id != message.BodyNetId || !float.IsFinite(message.Damage)) return;
        // Only bones the body is known to have count, so the list of tears can't be filled with junk.
        if (!body.Has<PressureLimitsComponent>() || !body.Get<PressureLimitsComponent>().Knows(message.Place)) return;
        foreach (var item in WornGear.Tear(Core.World, body, message.Place, message.Damage)) DirtyReliable<PressureProtectionComponent>(item);
    }
}
