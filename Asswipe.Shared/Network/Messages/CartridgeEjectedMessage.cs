using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

// Extraction can happen long after the trigger press, or without a shot at all.
public struct CartridgeEjectedMessage : INetworkMessage
{
    public uint Shooter;
    public string Ammo;
    public bool Live;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Shooter);
        writer.Put(Ammo);
        writer.Put(Live);
    }

    public void Deserialize(NetDataReader reader)
    {
        Shooter = reader.GetUInt();
        Ammo = reader.GetString();
        Live = reader.GetBool();
    }
}
