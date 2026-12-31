using System.Numerics;
using Silk.NET.Maths;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Server to client: someone else fired this shot. Each client works out for itself whom it hit and what that did.</summary>
public struct ShotFiredMessage : INetworkMessage
{
    public uint ShooterNetId;
    /// <summary>The shot's line, as the server had it.</summary>
    public Vector3D<double> Origin;
    public Vector3 Direction;
    /// <summary>Id of the AmmoPrototype.</summary>
    public string Ammo;
    public int ShotIndex;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(ShooterNetId);
        writer.Put(Origin.X); writer.Put(Origin.Y); writer.Put(Origin.Z);
        writer.Put(Direction.X); writer.Put(Direction.Y); writer.Put(Direction.Z);
        writer.Put(Ammo ?? string.Empty);
        writer.Put(ShotIndex);
    }

    public void Deserialize(NetDataReader reader)
    {
        ShooterNetId = reader.GetUInt();
        Origin = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        Direction = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        Ammo = reader.GetString();
        ShotIndex = reader.GetInt();
    }
}
