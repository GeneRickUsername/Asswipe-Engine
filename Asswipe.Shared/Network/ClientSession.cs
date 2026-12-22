using Asswipe.Shared.Network.Accounts;
using LiteNetLib;

namespace Asswipe.Shared.Network;

public class ClientSession
{
    public NetPeer Peer { get; }
    /// <summary>The entity PVS is centred on (the session's character).</summary>
    public NetEntity CameraEntity { get; set; }
    /// <summary>The logged-in account; null until the challenge is answered, and until then the session gets nothing.</summary>
    public Account? Account { get; set; }
    /// <summary>This connection's one-time key, for reading its login.</summary>
    public System.Security.Cryptography.ECDiffieHellman Exchange { get; } = LoginChannel.NewExchange();
    /// <summary>A password is being checked; further logins wait.</summary>
    public bool LoginPending { get; set; }
    /// <summary>When the server drops this connection: the time to log in by, or shortly after a refusal or ban. Null = never.</summary>
    public DateTime? DropAt { get; set; }
    public DateTime LoggedInAt { get; set; }
    public bool IsAdmin => Account?.Admin == true;
    /// <summary>The character spawned for this session; it leaves with the session if the session is still in it.</summary>
    public Entity SpawnedBody { get; set; } = Entity.Null;
    /// <summary>The character the server spawned for this client (with its pole and camera rig).</summary>
    public Entity PlayerEntity { get; set; } = Entity.Null;
    /// <summary>The player's ghost, while it is one.</summary>
    public Entity GhostEntity { get; set; } = Entity.Null;
    /// <summary>Sequence of the last PlayerInputMessage applied.</summary>
    public uint LastInputSequence { get; set; }
    public HashSet<uint> VisibleEntities { get; } = new();

    public ClientSession(NetPeer peer)
    {
        Peer = peer;
    }
}
