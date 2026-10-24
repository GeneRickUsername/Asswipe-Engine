using LiteNetLib;

namespace Asswipe.Client.Services;

public class ClientConnectionState
{
    public NetPeer? ServerPeer { get; private set; }
    public bool IsConnected => ServerPeer != null && ServerPeer.ConnectionState == ConnectionState.Connected;

    // The local entity representing the player/camera on this client
    public Entity LocalPlayerEntity { get; set; }

    public void OnConnected(NetPeer serverPeer)
    {
        ServerPeer = serverPeer;
    }

    public void OnDisconnected()
    {
        ServerPeer = default;
        LocalPlayerEntity = default;
    }
}