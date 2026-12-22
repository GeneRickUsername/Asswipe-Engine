using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Server to client, on connect: sign these bytes to log in.</summary>
public struct AccountChallengeMessage : INetworkMessage
{
    public byte[] Challenge;

    public void Serialize(NetDataWriter writer) => writer.PutBytesWithLength(Challenge);
    public void Deserialize(NetDataReader reader) => Challenge = reader.GetBytesWithLength();
}

/// <summary>Client to server: the account's public key, the signed challenge and the name to go by.</summary>
public struct AccountLoginMessage : INetworkMessage
{
    public byte[] PublicKey;
    public byte[] Signature;
    public string Name;

    public void Serialize(NetDataWriter writer)
    {
        writer.PutBytesWithLength(PublicKey);
        writer.PutBytesWithLength(Signature);
        writer.Put(Name);
    }

    public void Deserialize(NetDataReader reader)
    {
        PublicKey = reader.GetBytesWithLength();
        Signature = reader.GetBytesWithLength();
        Name = reader.GetString(128);
    }
}

/// <summary>Server to client: who you are here, or why you were not let in (<see cref="Refused"/> not empty).</summary>
public struct AccountStatusMessage : INetworkMessage
{
    public string Name;
    public bool Admin;
    public string Refused;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Name ?? "");
        writer.Put(Admin);
        writer.Put(Refused ?? "");
    }

    public void Deserialize(NetDataReader reader)
    {
        Name = reader.GetString(128);
        Admin = reader.GetBool();
        Refused = reader.GetString(256);
    }
}
