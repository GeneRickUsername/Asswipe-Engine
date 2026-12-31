using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: a blow has torn what the sender's body wears at a place.</summary>
public struct GearTornMessage : INetworkMessage
{
    public uint BodyNetId;
    public string Place;
    public float Damage;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(BodyNetId);
        writer.Put(Place);
        writer.Put(Damage);
    }

    public void Deserialize(NetDataReader reader)
    {
        BodyNetId = reader.GetUInt();
        Place = reader.GetString();
        Damage = reader.GetFloat();
    }
}
