using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>
/// A client's digest of one parry (or soft block) it resolved: who, with what, and the numbers that came out. Clients
/// simulate combat themselves; the server does not. It only compares what the clients tell it
/// (<see cref="Asswipe.Shared.Combat.ContactLedger"/>): the numbers must be possible for those weapons, and the two sides of
/// a fight, when both are clients, must roughly agree. Sent by a client when the fighter it controls is the attacker or the
/// defender.
/// </summary>
public struct ParryContactMessage : INetworkMessage
{
    /// <summary>The client's own count of contacts, so a lost or repeated one shows.</summary>
    public uint Sequence;
    public uint AttackerNetId, DefenderNetId;
    public string AttackerWeapon, DefenderWeapon;
    /// <summary><see cref="Asswipe.Shared.Prototypes.Combat.ZoneKind"/> of each side's zone.</summary>
    public byte AttackerZone, DefenderZone;
    public bool Parried;
    public float Quality, Impulse, ClosingSpeed, AttackerMass, DefenderMass, Peak;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(AttackerNetId);
        writer.Put(DefenderNetId);
        writer.Put(AttackerWeapon ?? string.Empty);
        writer.Put(DefenderWeapon ?? string.Empty);
        writer.Put(AttackerZone);
        writer.Put(DefenderZone);
        writer.Put(Parried);
        writer.Put(Quality);
        writer.Put(Impulse);
        writer.Put(ClosingSpeed);
        writer.Put(AttackerMass);
        writer.Put(DefenderMass);
        writer.Put(Peak);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        AttackerNetId = reader.GetUInt();
        DefenderNetId = reader.GetUInt();
        AttackerWeapon = reader.GetString();
        DefenderWeapon = reader.GetString();
        AttackerZone = reader.GetByte();
        DefenderZone = reader.GetByte();
        Parried = reader.GetBool();
        Quality = reader.GetFloat();
        Impulse = reader.GetFloat();
        ClosingSpeed = reader.GetFloat();
        AttackerMass = reader.GetFloat();
        DefenderMass = reader.GetFloat();
        Peak = reader.GetFloat();
    }
}
