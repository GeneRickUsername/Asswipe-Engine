using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Server to client: how the step came out that the receiver just finished.</summary>
public struct BuildResultMessage : INetworkMessage
{
    public bool Ruined;
    public sbyte Quality;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Ruined);
        writer.Put(Quality);
    }

    public void Deserialize(NetDataReader reader)
    {
        Ruined = reader.GetBool();
        Quality = reader.GetSByte();
    }
}
