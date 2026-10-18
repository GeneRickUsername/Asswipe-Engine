using LiteNetLib;

namespace Asswipe.Server;

public class ClientSession
{
    public NetPeer Peer { get; }
    public Entity CameraEntity { get; set; }
    public HashSet<uint> VisibleEntities { get; } = new();

    public ClientSession(NetPeer peer)
    {
        Peer = peer;
    }
}