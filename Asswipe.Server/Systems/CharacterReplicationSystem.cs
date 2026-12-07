using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;

namespace Asswipe.Server.Systems;

/// <summary>
/// Simulated characters change every tick; marks their transform, movement state and aim dirty so ServerPvsSystem sends
/// them in WorldStateSync (the next PrePhysics). Health is included so damage shows up on every client, and the firearm so
/// every client agrees on its rounds, chamber, slide, hammer and safety. Also publishes the input ack: only here, after the
/// tick has simulated the inputs received before it, does InputAck.Sequence move on.
/// </summary>
public sealed class CharacterReplicationSystem : EntitySystem
{
    [Dependency] private NetworkDirtyManager _dirty = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 100; // after movement and the rig have posed this tick

    private static readonly QueryDescription Characters = new QueryDescription()
        .WithAll<ReplicatedTag, NetworkIdComponent, CombatMovementComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Characters, (Entity e) =>
        {
            _dirty.MarkDirty<TransformComponent>(e);
            _dirty.MarkDirty<CombatMovementComponent>(e);
            if (Core.World.Has<AimComponent>(e)) _dirty.MarkDirty<AimComponent>(e);
            if (Core.World.Has<InputAckComponent>(e))
            {
                // Inputs received before this tick have now been simulated: the state sent next includes them.
                ref var ack = ref Core.World.Get<InputAckComponent>(e);
                ack.Sequence = ack.Received;
                _dirty.MarkDirty<InputAckComponent>(e);
            }
            if (Core.World.Has<Asswipe.Shared.Components.Weapons.FirearmComponent>(e)) _dirty.MarkDirty<Asswipe.Shared.Components.Weapons.FirearmComponent>(e);
            if (Core.World.Has<Asswipe.Shared.Components.Combat.HealthComponent>(e)) _dirty.MarkDirty<Asswipe.Shared.Components.Combat.HealthComponent>(e);
        });
    }
}
