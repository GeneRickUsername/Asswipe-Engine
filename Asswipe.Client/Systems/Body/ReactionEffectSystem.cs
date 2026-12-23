using System.Numerics;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Events.Reactions;
using Asswipe.Shared.Systems.EntityEffects;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Reactions;

namespace Asswipe.Client.Systems.Body;

/// <summary>Applies the effects of a reaction in a room to the bodies near it that this machine runs: all of them in single player, online its own.</summary>
public sealed class ReactionEffectSystem : EntitySystem
{
    [Dependency] private EntityEffectSystem _effects = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<BodyComponent, TransformComponent>();

    private readonly List<Entity> _near = new();

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<ReactionMessage>((_, m) =>
    {
        var grid = GetEntity(new NetEntity(m.GridNetId));
        if (!SkeletonHierarchy.IsAlive(grid)) return;
        var ev = new ReactionEvent(new BlockCell(m.X, m.Y, m.Z), m.Reaction, m.Seconds, m.Temperature, m.Pressure);
        EventBus.Raise(grid, ref ev);
    });

    [Event]
    public void OnReaction(Entity<BlockGridComponent> ent, ref ReactionEvent ev)
    {
        if (Proto.TryIndex<ReactionPrototype>(ev.Reaction) is not { Effects.Count: > 0 } reaction || !Core.World.Has<TransformComponent>(ent.Owner)) return;
        var place = Core.World.Get<TransformComponent>(ent.Owner);
        Vector3 at = place.Position.ToFloat() + Vector3.Transform(ev.Cell.Center, place.Rotation);
        _near.Clear();
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent t) =>
        {
            if (Vector3.Distance(t.Position.ToFloat(), at) <= reaction.Radius && (!_network.IsConnected || e == _player.LocalPlayer)) _near.Add(e);
        });
        foreach (var body in _near) _effects.Apply(reaction.Effects, new EntityEffectArgs(body, ev.Seconds, Temperature: ev.Temperature, Pressure: ev.Pressure));
    }
}
