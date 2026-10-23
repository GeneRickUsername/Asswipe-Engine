namespace Asswipe.Shared.Engine.Network;

public enum PacketType : byte
{
    WorldStateSync = 1,
    PlayerInput = 2,
    SpawnPlayer = 3
}