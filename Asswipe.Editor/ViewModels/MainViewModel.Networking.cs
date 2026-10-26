using System;
using Asswipe.Editor.Models;
using Asswipe.Engine;
using Asswipe.Shared.Network;
using LiteNetLib;

namespace Asswipe.Editor.ViewModels;

public partial class MainViewModel
{
    private void InitializeNetworking()
    {
        var listener = new EventBasedNetListener();

        _netClient = new NetManager(listener)
        {
            UnconnectedMessagesEnabled = true,
            BroadcastReceiveEnabled = true, // <-- CRITICAL: Required on the client to receive broadcast/unconnected responses!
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
            catch (Exception ex)
            {
                // TEMPORARY DEBUG: Log parsing errors instead of swallowing them silently
                Console.WriteLine($"[Client Error] Failed to parse unconnected discovery packet: {ex.Message}");
            }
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
            if (IoCManager.Resolve<NetworkEntityRegistry>() is { } ClientNetRegistry)
                ClientNetRegistry.Clear();
            IsStartupScreenVisible = true;
        };

        // 4. Handle incoming gameplay packets from server
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            if (reader.AvailableBytes < sizeof(byte)) return;
            byte packetTypeByte = reader.GetByte();

            // Route to our client replication handler
            PacketQueue.Enqueue(packetTypeByte, reader);
        };
    }
}
