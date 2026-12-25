using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>
/// What a client's character is doing at a machine, as a whole state: which machine (0 = none), the control it holds and
/// where the hand wants it, and the cursor. Sent reliable-ordered when it changes, and steadily while a control is held.
/// </summary>
public struct MachineInputMessage : INetworkMessage
{
    public uint Sequence;
    public uint MachineNetId;
    /// <summary>Held and hovered controls by index in the machine's list (-1 = none).</summary>
    public sbyte Grab, Hover;
    /// <summary>The held control's target, in its own units.</summary>
    public float Target;
    /// <summary>The control the other hand was left holding (-1 = none), and its target.</summary>
    public sbyte Held;
    public float HeldTarget;
    /// <summary>The pedal a foot presses all the way down (-1 = none).</summary>
    public sbyte Foot;
    public float CursorU, CursorV;
    /// <summary>They look around while a hand holds on, so their look is their own.</summary>
    public bool Away;

    public MachineInputMessage() { Grab = Hover = Held = Foot = -1; }

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(MachineNetId);
        writer.Put(Grab);
        writer.Put(Hover);
        writer.Put(Target);
        writer.Put(CursorU);
        writer.Put(CursorV);
        writer.Put(Held);
        writer.Put(HeldTarget);
        writer.Put(Foot);
        writer.Put(Away);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        MachineNetId = reader.GetUInt();
        Grab = reader.GetSByte();
        Hover = reader.GetSByte();
        Target = reader.GetFloat();
        CursorU = reader.GetFloat();
        CursorV = reader.GetFloat();
        Held = reader.GetSByte();
        HeldTarget = reader.GetFloat();
        Foot = reader.GetSByte();
        Away = reader.GetBool();
    }
}
