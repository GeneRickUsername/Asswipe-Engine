using Asswipe.Shared.Network;

namespace Asswipe.Shared.Engine.Components.Network;

/// <summary>
/// Attached to any entity managed by the server and synced to clients
/// </summary>
public struct NetworkIdComponent
{
    public NetEntity NetId;
}

/// <summary>
/// Tag component marking entities that need spatial replication / PVS tracking
/// </summary>
public struct ReplicatedTag
{
    public bool Dummy;
}
