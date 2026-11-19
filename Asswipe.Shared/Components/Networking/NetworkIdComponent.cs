using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Networking;

/// <summary>
/// Attached to any entity managed by the server and synced to clients
/// </summary>
public struct NetworkIdComponent : IComponent
{
    public NetEntity NetId;
}
