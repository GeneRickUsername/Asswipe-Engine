using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

[Flags]
public enum PlayerButtons : uint
{
    None = 0,
    Run = 1 << 0,
    Duck = 1 << 1,
    Jump = 1 << 2,         // edge
    QuickDuck = 1 << 3,    // edge
    Backstep = 1 << 4,     // edge (back leap)
    DodgeLeft = 1 << 5,    // edge
    DodgeRight = 1 << 6,   // edge
    Aiming = 1 << 7,
    Attack = 1 << 8,       // edge
    AttackHeld = 1 << 9,
    Heavy = 1 << 10,       // edge
    Throw = 1 << 11,       // edge
    Block = 1 << 12,
    Reload = 1 << 13,      // edge
    SwapNext = 1 << 14,    // edge
    FirearmDrawn = 1 << 15,
    Trigger = 1 << 16,
    TriggerPull = 1 << 17, // edge
    FollowLook = 1 << 18,  // the body follows the aim (aim camera on)
    CameraRelative = 1 << 20, // free movement relative to the camera (over the shoulder); off = tank controls
    Roll = 1 << 21,        // held: ball roll (starts on the press)
    StanceDown = 1 << 22,  // edge: one stance tier down (crawl, prone)
    LaneControls = 1 << 19, // side-view lane controls (the camera frames the lane from the side); off = tank controls
}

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
