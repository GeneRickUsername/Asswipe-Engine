using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;

namespace Asswipe.Server.Systems;

/// <summary>
/// Takes a client's word that its own body has died, so that the server and every other client know. A client can only bring
/// back a body whose death it reported itself; one the server killed stays dead.
/// </summary>
public sealed class BodyStateServerSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;

    private readonly HashSet<Entity> _reported = new();

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<BodyStateMessage>(OnBodyState);

    private void OnBodyState(NetPeer? peer, BodyStateMessage state)
    {
        var body = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)?.PlayerEntity ?? Entity.Null;
        if (!SkeletonHierarchy.IsAlive(body) || !body.Has<NetworkIdComponent>() || body.Get<NetworkIdComponent>().NetId.Id != state.BodyNetId) return;

        _reported.RemoveWhere(e => !SkeletonHierarchy.IsAlive(e));
        if (state.Dead && !body.Has<DeadComponent>())
        {
            AddComponent(body, new DeadComponent(state.Cause));
            _reported.Add(body);
            LogInfo($"NetId {state.BodyNetId} died: {state.Cause}.");
        }
        else if (!state.Dead && _reported.Remove(body)) RemoveComponent<DeadComponent>(body);
    }
}
