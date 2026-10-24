using LiteNetLib.Utils;

namespace Asswipe.Shared.Network;

public interface INetworkMessage
{
    void Serialize(NetDataWriter writer);
    void Deserialize(NetDataReader reader);
}