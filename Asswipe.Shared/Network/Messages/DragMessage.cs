using System.Numerics;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server, again and again while it lasts: the sender slides something loose around (its net id), or lets go of it (0).</summary>
public struct DragMessage : INetworkMessage
{
    public uint Thing;
    /// <summary>Where they have hold of it, in its own coordinates, and where that should go, from their feet.</summary>
    public Vector3 Grab, To;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Thing);
        foreach (var v in new[] { Grab, To })
        {
            writer.Put(v.X);
            writer.Put(v.Y);
            writer.Put(v.Z);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        Thing = reader.GetUInt();
        Grab = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        To = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
    }
}
