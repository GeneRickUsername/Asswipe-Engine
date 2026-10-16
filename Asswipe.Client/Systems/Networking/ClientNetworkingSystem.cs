using System.Numerics;
using Asswipe.Shared.Engine;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Client.Systems.Networking;

public class ClientNetworkSystem : EntitySystem
{
    private NetManager _netClient = default!;
    private NetPeer _serverPeer = default!;

    public void SendSpawnRequest(string entityPrototypeName, Vector3 spawnPosition)
    {
        NetDataWriter writer = new();
        writer.Put((byte)PacketType.SpawnEntityRequest); // Packet header
        writer.Put(entityPrototypeName);
        writer.Put(spawnPosition.X);
        writer.Put(spawnPosition.Y);
        writer.Put(spawnPosition.Z);

        _serverPeer.Send(writer, DeliveryMethod.ReliableOrdered);
    }
}