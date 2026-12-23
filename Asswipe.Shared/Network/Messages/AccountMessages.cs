using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Server to client, on connect: the server's identity and a signed one-time key (see LoginChannel).</summary>
public struct AccountHelloMessage : INetworkMessage
{
    public byte[] IdentityKey;
    public byte[] ExchangeKey;
    public byte[] Signature;

    public void Serialize(NetDataWriter writer)
    {
        writer.PutBytesWithLength(IdentityKey);
        writer.PutBytesWithLength(ExchangeKey);
        writer.PutBytesWithLength(Signature);
    }

    public void Deserialize(NetDataReader reader)
    {
        IdentityKey = reader.GetBytesWithLength();
        ExchangeKey = reader.GetBytesWithLength();
        Signature = reader.GetBytesWithLength();
    }
}

/// <summary>Client to server: the sealed username and password.</summary>
public struct AccountLoginMessage : INetworkMessage
{
    public byte[] ExchangeKey;
    public byte[] Nonce;
    public byte[] Sealed;
    public byte[] Tag;

    public void Serialize(NetDataWriter writer)
    {
        writer.PutBytesWithLength(ExchangeKey);
        writer.PutBytesWithLength(Nonce);
        writer.PutBytesWithLength(Sealed);
        writer.PutBytesWithLength(Tag);
    }

    public void Deserialize(NetDataReader reader)
    {
        ExchangeKey = reader.GetBytesWithLength();
        Nonce = reader.GetBytesWithLength();
        Sealed = reader.GetBytesWithLength();
        Tag = reader.GetBytesWithLength();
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
