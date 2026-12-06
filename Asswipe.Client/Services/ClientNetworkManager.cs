using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Asswipe.Shared.Network;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Client.Services;

/// <summary>
/// Client side of LiteNetLib: LAN discovery, direct server queries and the connection to a game server.
///
/// Discovery speaks the same unconnected protocol as ServerNetworkManager: the client sends the string
/// "DISCOVER_REQUEST"; a server answers with (string name, int playerCount). Broadcast finds LAN servers;
/// <see cref="Query"/> sends the same request to a specific host for servers outside the broadcast domain.
///
/// <see cref="PollEvents"/> is called once per frame on the main thread (by ClientNetworkSystem), so every
/// callback here runs on the engine thread and may touch ECS state.
/// </summary>
public sealed class ClientNetworkManager : EngineClass, IDisposable
{
    [Dependency] private NetworkEntityRegistry _netRegistry = default!;

    public const int DefaultPort = 7777;
    public const string AppConnectionKey = "AsswipeEngine_Key";
    public const string DiscoveryRequest = "DISCOVER_REQUEST";

    public sealed class DiscoveredServer
    {
        public required string Name { get; set; }
        public required IPEndPoint EndPoint { get; init; }
        public int PlayerCount { get; set; }
        public int PingMs { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public string Address => EndPoint.ToString();
    }

    private readonly NetManager _net;
    private readonly List<DiscoveredServer> _servers = new();
    private readonly Stopwatch _queryClock = new();
    private bool _disposed;

    public ClientConnectionState Connection { get; } = new();
    public IReadOnlyList<DiscoveredServer> Servers => _servers;

    /// <summary>Human-readable status for the UI ("Searching...", "Connected to ...", errors).</summary>
    public string Status { get; private set; } = "Idle";

    /// <summary>Incremented whenever <see cref="Servers"/> or <see cref="Status"/> changes, so views can redraw cheaply.</summary>
    public int Revision { get; private set; }

    public bool IsConnecting { get; private set; }
    public bool IsConnected => Connection.IsConnected;

    public event Action? Connected;
    public event Action<DisconnectReason>? Disconnected;

    public ClientNetworkManager()
    {
        var listener = new EventBasedNetListener();
        listener.NetworkReceiveUnconnectedEvent += OnUnconnectedReceive;
        listener.PeerConnectedEvent += OnPeerConnected;
        listener.PeerDisconnectedEvent += OnPeerDisconnected;
        listener.NetworkReceiveEvent += OnNetworkReceive;
        listener.NetworkErrorEvent += (endPoint, error) => SetStatus($"Network error from {endPoint}: {error}");

        _net = new NetManager(listener)
        {
            UnconnectedMessagesEnabled = true,
            BroadcastReceiveEnabled = true, // needed to receive replies to broadcast discovery
            UpdateTime = 15,
            AutoRecycle = true
        };

        if (!_net.Start())
            LogError("Failed to start the LiteNetLib client socket.");
    }

    public void PollEvents()
    {
        if (_net.IsRunning)
            _net.PollEvents();
    }

    /// <summary>Clears the list and broadcasts a discovery request on the LAN.</summary>
    public void DiscoverLan(int port = DefaultPort)
    {
        _servers.Clear();
        _queryClock.Restart();

        var writer = new NetDataWriter();
        writer.Put(DiscoveryRequest);

        bool sent = _net.SendBroadcast(writer, port);
        SetStatus(sent ? $"Searching for LAN servers on port {port}..." : "Broadcast failed (no network?)");
    }

    /// <summary>Queries one host directly ("host" or "host:port").</summary>
    public bool Query(string address)
    {
        if (!TryParseEndPoint(address, out var endPoint, out string error))
        {
            SetStatus(error);
            return false;
        }

        _queryClock.Restart();
        var writer = new NetDataWriter();
        writer.Put(DiscoveryRequest);
        _net.SendUnconnectedMessage(writer, endPoint);
        SetStatus($"Querying {endPoint}...");
        return true;
    }

    public bool Connect(string address)
    {
        if (!TryParseEndPoint(address, out var endPoint, out string error))
        {
            SetStatus(error);
            return false;
        }

        return Connect(endPoint);
    }

    public bool Connect(IPEndPoint endPoint)
    {
        if (IsConnected || IsConnecting)
            Disconnect();

        var writer = new NetDataWriter();
        writer.Put(AppConnectionKey);

        var peer = _net.Connect(endPoint, writer);
        IsConnecting = peer != null;
        SetStatus(IsConnecting ? $"Connecting to {endPoint}..." : $"Could not start connection to {endPoint}");
        return IsConnecting;
    }

    public void Disconnect()
    {
        _net.DisconnectAll();
        IsConnecting = false;
    }

    private void OnUnconnectedReceive(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
        try
        {
            string name = reader.GetString();
            int players = reader.AvailableBytes >= sizeof(int) ? reader.GetInt() : 0;
            int ping = (int)_queryClock.ElapsedMilliseconds;

            var existing = _servers.FirstOrDefault(s => s.EndPoint.Equals(remoteEndPoint));
            if (existing != null)
            {
                existing.Name = name;
                existing.PlayerCount = players;
                existing.PingMs = ping;
                existing.LastSeenUtc = DateTime.UtcNow;
            }
            else
            {
                _servers.Add(new DiscoveredServer
                {
                    Name = name,
                    EndPoint = remoteEndPoint,
                    PlayerCount = players,
                    PingMs = ping,
                    LastSeenUtc = DateTime.UtcNow
                });
            }

            SetStatus($"Found {_servers.Count} server(s).");
        }
        catch (Exception ex)
        {
            LogWarning($"Ignoring malformed discovery reply from {remoteEndPoint}: {ex.Message}");
        }
    }

    private void OnPeerConnected(NetPeer peer)
    {
        IsConnecting = false;
        Connection.OnConnected(peer);
        SetStatus($"Connected to {peer.Address}:{peer.Port}");
        Connected?.Invoke();
    }

    private void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
    {
        IsConnecting = false;
        Connection.OnDisconnected();
        _netRegistry.Clear();
        SetStatus($"Disconnected: {info.Reason}");
        Disconnected?.Invoke(info.Reason);
    }

    private static void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        if (reader.AvailableBytes < sizeof(byte)) return;

        // Gameplay packets are applied by ClientPacketConsumerSystem
        byte packetType = reader.GetByte();
        PacketQueue.Enqueue(packetType, reader);
    }

    private void SetStatus(string status)
    {
        Status = status;
        Revision++;
    }

    public static bool TryParseEndPoint(string address, out IPEndPoint endPoint, out string error)
    {
        endPoint = null!;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(address))
        {
            error = "Enter an address (host or host:port).";
            return false;
        }

        string host = address.Trim();
        int port = DefaultPort;

        int colon = host.LastIndexOf(':');
        if (colon > 0 && host.IndexOf(':') == colon)
        {
            if (!int.TryParse(host[(colon + 1)..], out port) || port is <= 0 or > 65535)
            {
                error = $"Invalid port in '{address}'.";
                return false;
            }
            host = host[..colon];
        }

        if (!IPAddress.TryParse(host, out var ip))
        {
            try
            {
                ip = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                     ?? Dns.GetHostAddresses(host).First();
            }
            catch (Exception ex)
            {
                error = $"Cannot resolve '{host}': {ex.Message}";
                return false;
            }
        }

        endPoint = new IPEndPoint(ip, port);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _net.Stop();
    }
}
