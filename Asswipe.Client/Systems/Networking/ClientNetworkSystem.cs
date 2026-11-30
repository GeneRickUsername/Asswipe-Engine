using System.Numerics;
using Asswipe.Shared.Engine;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Client.Systems.Networking;

/*
public class ClientNetworkSystem : EntitySystem
{
    private NetManager _netClient = default!;
    private NetPeer _serverPeer = default!;

    private readonly NetDataWriter _writer = new();

    public void SendSpawnRequest(string entityPrototypeName, Vector3 spawnPosition)
    {
        _writer.Put((byte)PacketType.SpawnEntityRequest); // Packet header
        _writer.Put(entityPrototypeName);
        _writer.Put(spawnPosition.X);
        _writer.Put(spawnPosition.Y);
        _writer.Put(spawnPosition.Z);

        _serverPeer.Send(_writer, DeliveryMethod.ReliableOrdered);
    }
}
*/
