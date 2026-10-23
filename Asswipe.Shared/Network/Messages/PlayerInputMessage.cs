using LiteNetLib.Utils;

namespace Asswipe.Shared.Engine.Network.Messages;

public struct PlayerInputMessage : INetworkMessage
{
    public float MoveX;
    public float MoveY;
    public bool IsJumping;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(MoveX);
        writer.Put(MoveY);
        writer.Put(IsJumping);
    }

    public void Deserialize(NetDataReader reader)
    {
        MoveX = reader.GetFloat();
        MoveY = reader.GetFloat();
        IsJumping = reader.GetBool();
    }
}