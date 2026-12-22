using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Other players' shots: raised here as if fired here, so they are heard and do their damage.</summary>
public sealed class RemoteShotSystem : EntitySystem
{
    [Dependency] private NetworkEntityRegistry _entities = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<ShotFiredMessage>((_, shot) =>
    {
        if (!_entities.TryGetEntity(new NetEntity(shot.ShooterNetId), out var shooter) || !SkeletonHierarchy.IsAlive(shooter)) return;
        var ev = new FirearmTriggerEvent(shooter, TriggerResult.Fired, shot.Origin, shot.Direction, shot.Ammo, shot.ShotIndex);
        EventBus.Send(ref ev);
    });
}
