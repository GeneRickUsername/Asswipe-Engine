namespace Asswipe.Shared.Network;

public class ClientNetworkSession
{
    public ulong ClientId;
    public Entity CameraEntity;
    public HashSet<NetEntity> VisibleEntities = new();
}