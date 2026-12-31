using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Networking;

/// <summary>Tells the server where this player's ghost is, and gives the other ghosts it can see their floating hands.</summary>
public sealed class GhostViewSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 6; // after our own ghost has moved

    private const float SendInterval = 1f / 30f;
    private static readonly QueryDescription Ghosts = new QueryDescription().WithAll<GhostBodyComponent, TransformComponent>();

    private readonly Dictionary<Entity, (Entity[] Hands, Entity[] Gloves)> _parts = new();
    private readonly List<Entity> _ghosts = new();
    private float _wait;

    public override void Update(float deltaTime)
    {
        SendPose(deltaTime);

        _ghosts.Clear();
        Core.World.Query(in Ghosts, (Entity e, ref GhostBodyComponent ghost) => { if (ghost.Admin) _ghosts.Add(e); });
        foreach (var ghost in _ghosts)
        {
            if (!_parts.TryGetValue(ghost, out var parts)) _parts[ghost] = parts = GiveHands(ghost);
            var eyes = ghost.Get<TransformComponent>();
            for (int i = 0; i < GhostBodyComponent.HandCount; i++)
            {
                var at = GhostBodyComponent.HandAt(eyes, i);
                Move(parts.Hands[i], at, eyes.Rotation);
                Move(parts.Gloves[i], at, eyes.Rotation);
            }
        }
    }

    private void SendPose(float deltaTime)
    {
        if ((_wait -= deltaTime) > 0f || !_network.IsConnected || _network.Connection.ServerPeer is not { } server) return;
        var ghost = AdminGhostSystem.FindGhost(Core.World);
        if (ghost == Entity.Null || !ghost.Has<NetworkIdComponent>()) return;
        _wait = SendInterval;
        var eyes = ghost.Get<TransformComponent>();
        Core.NetworkMessageManager.SendMessage(server, new GhostPoseMessage { Position = eyes.Position, Rotation = eyes.Rotation }, DeliveryMethod.Sequenced);
    }

    private (Entity[], Entity[]) GiveHands(Entity ghost)
    {
        var hands = new Entity[GhostBodyComponent.HandCount];
        var gloves = new Entity[GhostBodyComponent.HandCount];
        for (int i = 0; i < hands.Length; i++)
        {
            hands[i] = SpawnEntity();
            AddComponent(hands[i], new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
            AddComponent(hands[i], new HandComponent { Left = i != 0 });
            gloves[i] = Proto.SpawnFromPrototype("AdminGhostGlove");
        }
        AddComponent(ghost, new HandsComponent { Hands = hands });
        AddComponent(ghost, new ActiveHandComponent { Hand = hands[0] });
        return (hands, gloves);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (!_parts.Remove(ev.Entity, out var parts)) return;
        foreach (var part in parts.Hands.Concat(parts.Gloves)) DespawnEntity(part);
    }

    private static void Move(Entity e, Vector3D<double> position, Quaternion rotation)
    {
        if (!SkeletonHierarchy.IsAlive(e)) return;
        ref var t = ref e.Get<TransformComponent>();
        t.Position = position;
        t.Rotation = rotation;
        t.WorldMatrix = t.LocalMatrix;
    }
}
