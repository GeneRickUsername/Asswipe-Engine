namespace Asswipe.Shared.Network;

public enum PacketType : byte
{
    Unknown = 0,
    WorldStateSync = 1,
    PlayerInput = 2,
    SpawnPlayer = 3,
    EntitySpawnSync = 4,
    EntityDespawnSync = 5,
}