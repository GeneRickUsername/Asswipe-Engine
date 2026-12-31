using Asswipe.Shared.Data.Skills;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: an admin's <c>skill</c>, <c>talent</c> or <c>attribute</c> command.</summary>
public struct TraitRequestMessage : INetworkMessage
{
    /// <summary>The NetEntity id of who it is about.</summary>
    public uint Target;
    public TraitChange Change;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Target);
        writer.Put((byte)Change.Kind);
        writer.Put((byte)Change.Mode);
        writer.Put(Change.Amount);
        writer.Put(Change.Name);
    }

    public void Deserialize(NetDataReader reader)
    {
        Target = reader.GetUInt();
        var kind = (TraitKind)reader.GetByte();
        var mode = (TraitChangeMode)reader.GetByte();
        int amount = reader.GetInt();
        Change = new TraitChange(kind, reader.GetString(64), mode, amount);
    }
}

/// <summary>Server to client: what came of a <see cref="TraitRequestMessage"/>.</summary>
public struct TraitAnswerMessage : INetworkMessage
{
    public bool Done;
    public string Text;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Done);
        writer.Put(Text);
    }

    public void Deserialize(NetDataReader reader)
    {
        Done = reader.GetBool();
        Text = reader.GetString(256);
    }
}
