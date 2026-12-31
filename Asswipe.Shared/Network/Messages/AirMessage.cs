using Asswipe.Shared.Data.Atmosphere;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Server to client: the air at the head of the client's own body, whenever it has changed enough to matter.</summary>
public struct AirMessage : INetworkMessage
{
    public uint BodyNetId;
    public Air Air;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(BodyNetId);
        writer.Put(Air.Pressure);
        writer.Put(Air.Temperature);
        writer.Put((byte)Math.Min(Air.Gases?.Count ?? 0, byte.MaxValue));
        if (Air.Gases == null) return;
        foreach (var (gas, part) in Air.Gases.Take(byte.MaxValue))
        {
            writer.Put(gas);
            writer.Put(part);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        BodyNetId = reader.GetUInt();
        float pressure = reader.GetFloat(), temperature = reader.GetFloat();
        var gases = new Dictionary<string, float>();
        for (int left = reader.GetByte(); left > 0; left--)
        {
            string gas = reader.GetString();
            gases[gas] = reader.GetFloat();
        }
        Air = Air.Of(pressure, temperature, gases);
    }
}
