using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Other players' shots: raised here as if fired here, so they are heard and do their damage.</summary>
public sealed class RemoteShotSystem : EntitySystem
{
    [Dependency] private NetworkEntityRegistry _entities = default!;

    [Dependency] private FirearmSystem _guns = default!;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<CartridgeEjectedMessage>((_, msg) =>
        {
            if (!_entities.TryGetEntity(new NetEntity(msg.Shooter), out var shooter) || !SkeletonHierarchy.IsAlive(shooter) ||
                Proto.TryIndex<AmmoPrototype>(msg.Ammo) is not { } ammo) return;
            var item = msg.Live ? _guns.CreateCartridge(msg.Ammo) :
                Core.World.Create(new CasingComponent { Kind = ammo.Casing, Spent = true });
            var ev = new CartridgeEjectedEvent(shooter, item, msg.Ammo, msg.Live);
            EventBus.Send(ref ev);
        });
        Core.NetworkMessageManager.Subscribe<ShotFiredMessage>((_, shot) =>
        {
            if (!_entities.TryGetEntity(new NetEntity(shot.ShooterNetId), out var shooter) || !SkeletonHierarchy.IsAlive(shooter)) return;
            var ev = new FirearmTriggerEvent(shooter, TriggerResult.Fired, shot.Origin, shot.Direction, shot.Ammo, shot.ShotIndex);
            EventBus.Send(ref ev);
        });
    }
}
