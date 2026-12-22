using LiteNetLib;

namespace Asswipe.Shared.Network;

public class ClientSession
{
    public NetPeer Peer { get; }
    /// <summary>The entity PVS is centred on (the session's character).</summary>
    public NetEntity CameraEntity { get; set; }
    /// <summary>Logged in with the admin password.</summary>
    public bool IsAdmin { get; set; }
    /// <summary>The character the server spawned for this client (with its pole and camera rig).</summary>
    public Entity PlayerEntity { get; set; } = Entity.Null;
    /// <summary>Sequence of the last PlayerInputMessage applied.</summary>
    public uint LastInputSequence { get; set; }
    public HashSet<uint> VisibleEntities { get; } = new();

    public ClientSession(NetPeer peer)
    {
        Peer = peer;
    }
}
