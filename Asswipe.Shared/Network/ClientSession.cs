using LiteNetLib;

namespace Asswipe.Shared.Network;

public class ClientSession
{
    public NetPeer Peer { get; }
    public NetEntity CameraEntity { get; set; }
    public HashSet<uint> VisibleEntities { get; } = new();

    public ClientSession(NetPeer peer)
    {
        Peer = peer;
    }
}
