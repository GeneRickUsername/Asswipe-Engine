using System.Numerics;
using Asswipe.Shared.Data.Space;
using LiteNetLib.Utils;
using Silk.NET.Maths;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Only the assigned simulator reports the chassis. Controls and fuel stay on the machine.</summary>
public struct CarMotionMessage : INetworkMessage
{
    public uint Car, Lease, Sequence;
    public ShipMotion Motion;
    public bool Grounded, Coupled, Impact;
    public float Slip;

    public void Serialize(NetDataWriter w)
    {
        void Put(Vector3 v) { w.Put(v.X); w.Put(v.Y); w.Put(v.Z); }
        var m = Motion;
        w.Put(Car); w.Put(Lease); w.Put(Sequence);
        w.Put(m.Position.X); w.Put(m.Position.Y); w.Put(m.Position.Z);
        w.Put(m.Rotation.X); w.Put(m.Rotation.Y); w.Put(m.Rotation.Z); w.Put(m.Rotation.W);
        w.Put(m.Velocity.X); w.Put(m.Velocity.Y); w.Put(m.Velocity.Z);
        Put(m.Turning); Put(m.Push);
        w.Put(Grounded); w.Put(Coupled); w.Put(Impact); w.Put(Slip);
    }

    public void Deserialize(NetDataReader r)
    {
        Vector3 Read() => new(r.GetFloat(), r.GetFloat(), r.GetFloat());
        Vector3D<double> Wide() => new(r.GetDouble(), r.GetDouble(), r.GetDouble());
        Car = r.GetUInt(); Lease = r.GetUInt(); Sequence = r.GetUInt();
        Motion = new ShipMotion(Wide(), new Quaternion<double>(r.GetDouble(), r.GetDouble(), r.GetDouble(), r.GetDouble()), Wide(), Read(), Read());
        Grounded = r.GetBool(); Coupled = r.GetBool(); Impact = r.GetBool(); Slip = r.GetFloat();
    }
}
