using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Body;
using LiteNetLib;

namespace Asswipe.Client.Systems.Body;

/// <summary>Cuts and holes tear suits and masks. The server is told about the player's own, so everyone sees the tear.</summary>
public sealed class GearTearSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (!SkeletonHierarchy.IsAlive(ev.Target) || ev.Result.BodyDamage <= 0f || ev.Result.Wound == WoundKind.Crushing || string.IsNullOrEmpty(ev.Bone)) return;
        if (WornGear.Tear(Core.World, ev.Target, ev.Bone, ev.Result.BodyDamage).Count == 0) return;
        if (_network.IsConnected && ev.Target == _player.LocalPlayer && _network.Connection.ServerPeer is { } server)
            Core.NetworkMessageManager.SendMessage(server,
                new GearTornMessage { BodyNetId = _player.AssignedNetId, Place = ev.Bone, Damage = ev.Result.BodyDamage }, DeliveryMethod.ReliableOrdered);
    }
}
