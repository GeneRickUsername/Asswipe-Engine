using System;
using System.Collections.ObjectModel;
using System.Net;
using System.Threading.Tasks;
using Asswipe.Client.Services;
using Asswipe.Editor.Models;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Editor.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private NetManager? _netClient;
    private const string AppConnectionKey = "AsswipeEngine_Key";
    private const int DiscoveryPort = 7777;

    // Client connection state tracker
    public ClientConnectionState ConnectionState { get; } = new();

    [ObservableProperty]
    private string _logicFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private string _renderFpsText = "0.0 FPS (0.00 ms)";

    [ObservableProperty]
    private bool _isStartupScreenVisible = true;

    [ObservableProperty]
    private bool _isServerBrowserOpen = false;

    [ObservableProperty]
    private ServerInfo? _selectedServer;

    public ObservableCollection<ServerInfo> Servers { get; } = new();

    public MainViewModel()
    {
        InitializeNetworking();
        _ = StartMetricsLoop();
    }

    private void InitializeNetworking()
    {
        var listener = new EventBasedNetListener();

        _netClient = new NetManager(listener)
        {
            UnconnectedMessagesEnabled = true,
            UpdateTime = 15
        };
        _netClient.Start();

        // 1. Handle LAN discovery responses
        listener.NetworkReceiveUnconnectedEvent += (remoteEndPoint, reader, messageType) =>
        {
            try
            {
                string serverName = reader.GetString();
                string serverIp = remoteEndPoint.Address.ToString();
                string playerCount = reader.GetInt().ToString();

                bool exists = false;
                foreach (var s in Servers)
                {
                    if (s.Address == serverIp) { exists = true; break; }
                }

                if (!exists)
                {
                    Servers.Add(new ServerInfo
                    {
                        Name = serverName,
                        Address = serverIp,
                        PlayerCount = playerCount,
                        Ping = _netClient.PingInterval
                    });
                }
            }
            catch { /* Ignore malformed packets */ }
        };

        // 2. Handle successful connection to a server
        listener.PeerConnectedEvent += peer =>
        {
            ConnectionState.OnConnected(peer);
            IsStartupScreenVisible = false;
            IsServerBrowserOpen = false;
        };

        // 3. Handle disconnection from server
        listener.PeerDisconnectedEvent += (peer, disconnectInfo) =>
        {
            ConnectionState.OnDisconnected();
            // ClientNetRegistry.Clear(); Move to system event.
            IsStartupScreenVisible = true; // Return to startup / main menu
        };

        // 4. Handle incoming gameplay packets from server (PVS sync, state updates, etc.)
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            if (reader.AvailableBytes < sizeof(byte)) return;
            byte packetTypeByte = reader.GetByte();

            // Route packet based on your shared PacketType enum
            // e.g., if (packetTypeByte == (byte)PacketType.WorldStateSync) { ... }
        };
    }

    private async Task StartMetricsLoop()
    {
        while (true)
        {
            double logicDt = EngineMetrics.LogicTime.TotalMilliseconds;
            double renderDt = EngineMetrics.RenderTime.TotalMilliseconds;

            LogicFpsText = $"{1000.0f / Math.Max(logicDt, 0.0001f):F1} ({logicDt:F2} ms)";
            RenderFpsText = $"{1000.0f / Math.Max(renderDt, 0.0001f):F1} ({renderDt:F2} ms)";

            _netClient?.PollEvents();
            await Task.Delay(15);
        }
    }

    [RelayCommand]
    private void OpenServerBrowser()
    {
        IsServerBrowserOpen = true;
        _ = RefreshServerListAsync();
    }

    [RelayCommand]
    private void CloseServerBrowser()
    {
        IsServerBrowserOpen = false;
    }

    [RelayCommand]
    private async Task RefreshServerListAsync()
    {
        Servers.Clear();

        // Broadcast a LAN discovery ping using SendUnconnectedMessage
        if (_netClient != null && _netClient.IsRunning)
        {
            var writer = new NetDataWriter();
            writer.Put("DISCOVER_REQUEST");
            _netClient.SendUnconnectedMessage(writer, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
        }

        await Task.Delay(800);
    }

    [RelayCommand]
    private void ConnectToServer(ServerInfo? server)
    {
        if (server == null || _netClient == null) return;

        var parts = server.Address.Split(':');
        string ip = parts[0];
        int port = parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 7777;

        var writer = new NetDataWriter();
        writer.Put(AppConnectionKey);

        _netClient.Connect(ip, port, writer);
    }

    [RelayCommand]
    private void OpenSettings() { /* TODO */ }

    [RelayCommand]
    private void ExitGame() => Environment.Exit(0);
}