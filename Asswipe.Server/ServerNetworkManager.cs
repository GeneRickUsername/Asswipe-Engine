using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine.Components.Network;
using Asswipe.Shared.Network;
using Flecs.NET.Core;
using LiteNetLib;

namespace Asswipe.Server.Network;

public class ServerNetworkManager : EngineClass, INetEventListener
{
    private NetManager _server = default!;
    public readonly Dictionary<NetPeer, ClientSession> Sessions = new();

    public IEnumerable<ClientSession> ActiveSessions => Sessions.Values;

    public void Start(int port)
    {
        _server = new NetManager(this);
        _server.Start(port);
    }

    public void PollEvents()
    {
        _server.PollEvents();
    }

    // --- LiteNetLib Event Listeners ---
    public void OnConnectionRequest(ConnectionRequest request)
    {
        request.Accept();
    }
    
    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        byte packetType = reader.GetByte();
        if (packetType == (byte)PacketType.SpawnEntityRequest)
        {
            string proto = reader.GetString();
            Vector3 pos = new(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());

            // 1. Authoritatively create the entity on the server World
            Entity serverEntity = _world.Entity()
                .Set(new TransformComponent { Position = pos.ToDouble() })
                .Set(new NetworkIdComponent { NetId = new NetEntity(GetNextNetId()) })
                .Set(new ReplicatedTag());

            // 2. It will now automatically be picked up by your ServerPvsSystem 
            // and broadcasted to visible clients on the next tick!
        }
    }

    public void OnPeerConnected(NetPeer peer)
    {
        var session = new ClientSession
        {
            Peer = peer,
            // You can assign a CameraEntity to this player later when they spawn
        };
        Sessions[peer] = session;
        Console.WriteLine($"[Server] Client connected: {peer.EndPoint}");
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        Sessions.Remove(peer);
        Console.WriteLine($"[Server] Client disconnected: {peer.EndPoint}");
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        byte packetType = reader.GetByte();
        if (packetType == (byte)PacketType.SpawnEntityRequest)
        {
            string proto = reader.GetString();
            Vector3 pos = new(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());

            // 1. Authoritatively create the entity on the server World
            Entity serverEntity = _world.Entity()
                .Set(new TransformComponent { Position = pos.ToDouble() })
                .Set(new NetworkIdComponent { NetId = new NetEntity(GetNextNetId()) })
                .Set(new ReplicatedTag());

            // 2. It will now automatically be picked up by your ServerPvsSystem 
            // and broadcasted to visible clients on the next tick!
        }
    }

    public void OnNetworkError(IPEndPoint endPoint, SocketError socketError) { }
    public void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }
    public void OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
}

public class ClientSession
{
    public NetPeer Peer = default!;
    public Entity CameraEntity;
    public readonly HashSet<NetEntity> VisibleEntities = new();
}