using LiteNetLib.Utils;

namespace Asswipe.Shared.Engine.Network;

public interface INetworkMessage
{
    void Serialize(NetDataWriter writer);
    void Deserialize(NetDataReader reader);
}