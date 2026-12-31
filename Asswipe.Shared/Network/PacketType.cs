namespace Asswipe.Shared.Network;

public enum PacketType : byte
{
    Unknown = 0,
    WorldStateSync = 1,
    PlayerInput = 2,
    SpawnPlayer = 3,
    EntitySpawnSync = 4,
    EntityDespawnSync = 5,
    /// <summary>An <see cref="INetworkMessage"/>: [ushort message id][payload], routed by NetworkMessageManager.</summary>
    Message = 6,
    /// <summary>Components taken off entities: [ushort entities] then per entity [uint net id][ushort count][type names].</summary>
    ComponentRemoveSync = 7,
}