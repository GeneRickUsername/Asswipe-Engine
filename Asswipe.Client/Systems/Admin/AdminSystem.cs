using Asswipe.Client.Services;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network.Messages;

namespace Asswipe.Client.Systems.Admin;

/// <summary>
/// Whether this player may use admin tools (the spawn menu, <c>aghost</c>): always offline; on a server only if their
/// account there is an admin.
/// </summary>
public sealed class AdminSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    private bool _granted;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public bool IsAdmin => !_network.IsConnected || _granted;

    public override void RegisterSystem() =>
        Core.NetworkMessageManager.Subscribe<AccountStatusMessage>((_, m) => _granted = m.Admin);

    public override void Update(float deltaTime)
    {
        if (!_network.IsConnected) _granted = false;
    }
}
