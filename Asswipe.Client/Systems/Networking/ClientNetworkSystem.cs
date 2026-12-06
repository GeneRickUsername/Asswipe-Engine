using Asswipe.Client.Services;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Networking;

/// <summary>
/// Pumps the LiteNetLib client once per frame on the engine thread, before packets are consumed.
/// </summary>
public sealed class ClientNetworkSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -200; // before ClientPacketConsumerSystem (0) and the widget systems

    public override void Update(float deltaTime) => _network.PollEvents();
}
