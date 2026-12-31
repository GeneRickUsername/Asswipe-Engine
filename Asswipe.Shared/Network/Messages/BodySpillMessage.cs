using Silk.NET.Maths;
using System.Numerics;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: where drops from the sender's own body landed since the last one, added up by place.</summary>
public struct BodySpillMessage : INetworkMessage
{
    public const int Most = 64;

    public uint BodyNetId;
    public (Vector3D<double> Point, Vector3 Normal, string Fluid, float Litres)[] Drops;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(BodyNetId);
        writer.Put((byte)Math.Min(Drops.Length, Most));
        foreach (var (point, normal, fluid, litres) in Drops.Take(Most))
        {
            writer.Put(point.X); writer.Put(point.Y); writer.Put(point.Z);
            writer.Put(normal.X); writer.Put(normal.Y); writer.Put(normal.Z);
            writer.Put(fluid);
            writer.Put(litres);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        BodyNetId = reader.GetUInt();
        Drops = new (Vector3D<double>, Vector3, string, float)[Math.Min((int)reader.GetByte(), Most)];
        for (int i = 0; i < Drops.Length; i++)
            Drops[i] = (new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble()), new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat()),
                reader.GetString(), reader.GetFloat());
    }
}
