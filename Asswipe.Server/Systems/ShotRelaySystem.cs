using Arch.Core.Extensions;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Weapons;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Tells every client but the shooter's own about each shot. The server decides that a gun fired and along which line; what
/// it hits and does is worked out on the clients, which are the ones with bodies.
/// </summary>
public sealed class ShotRelaySystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    [Event]
    public void OnTrigger(ref FirearmTriggerEvent ev)
    {
        if (ev.Result != TriggerResult.Fired || !ev.Shooter.IsAlive() || !ev.Shooter.Has<NetworkIdComponent>()) return;
        var shot = new ShotFiredMessage
        {
            ShooterNetId = ev.Shooter.Get<NetworkIdComponent>().NetId.Id,
            Origin = ev.Origin, Direction = ev.Direction, Ammo = ev.Ammo, ShotIndex = ev.ShotIndex,
        };
        foreach (var session in _net.ActiveSessions)
            if (session.PlayerEntity != ev.Shooter) Core.NetworkMessageManager.SendMessage(session.Peer, shot, DeliveryMethod.ReliableOrdered);
    }
}
