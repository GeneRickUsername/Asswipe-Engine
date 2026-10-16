using System.Net;
using System.Net.Sockets;
using Asswipe.Shared.Network;
using Flecs.NET.Core;
using LiteNetLib;

namespace Asswipe.Server.Network;

public class ServerNetworkManager : INetEventListener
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
        // Handle incoming client packets (like inputs) here if needed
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