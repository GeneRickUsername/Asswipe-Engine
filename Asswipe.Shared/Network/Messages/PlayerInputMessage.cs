using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>
/// One client frame of control for the character the server assigned to it: movement axes and buttons (held and
/// edge-triggered, which the server ORs in until its next tick consumes them), and the world aim. Sent every frame,
/// reliable-ordered, so edges are never lost. The server applies it to the session's character's CombatMovement,
/// Aim and CombatAction intents and simulates authoritatively.
/// </summary>
public struct PlayerInputMessage : INetworkMessage
{
    public uint Sequence;
    public float MoveX;
    public float MoveY;
    public PlayerButtons Buttons;
    public float AimYaw;
    public float AimPitch;
    /// <summary>Slot to swap to (-1 unarmed), or sbyte.MinValue for none.</summary>
    public sbyte SwapTo;
    /// <summary>Firearm handling step started this frame (edge; FirearmStep.None for none).</summary>
    public Asswipe.Shared.Components.Weapons.FirearmStep HandlingStep;

    public bool IsJumping => (Buttons & PlayerButtons.Jump) != 0;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(MoveX);
        writer.Put(MoveY);
        writer.Put((uint)Buttons);
        writer.Put(AimYaw);
        writer.Put(AimPitch);
        writer.Put(SwapTo);
        writer.Put((byte)HandlingStep);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        MoveX = reader.GetFloat();
        MoveY = reader.GetFloat();
        Buttons = (PlayerButtons)reader.GetUInt();
        AimYaw = reader.GetFloat();
        AimPitch = reader.GetFloat();
        SwapTo = reader.GetSByte();
        HandlingStep = (Asswipe.Shared.Components.Weapons.FirearmStep)reader.GetByte();
    }
}

