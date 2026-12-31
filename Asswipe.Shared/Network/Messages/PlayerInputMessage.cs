using System.Numerics;
using LiteNetLib.Utils;
using Asswipe.Shared.Components.Weapons;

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
    /// <summary>How far down (0..1) to crouch for work at some height.</summary>
    public float Stoop;
    /// <summary>The machine it keeps its place at (net id), or 0, and whether that is at its board bay.</summary>
    public uint Station;
    public bool StationBoard;
    public float AimYaw;
    public float AimPitch;
    // Relative to the character origin in world axes (preserves precision far from the map origin).
    public Vector3 MuzzleOffset, MuzzleDirection;
    /// <summary>Slot to swap to (-1 unarmed), or sbyte.MinValue for none.</summary>
    public sbyte SwapTo;
    /// <summary>Firearm handling step started this frame (edge; FirearmStep.None for none).</summary>
    public FirearmStep HandlingStep;

    public bool IsJumping => (Buttons & PlayerButtons.Jump) != 0;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(MoveX);
        writer.Put(MoveY);
        writer.Put((uint)Buttons);
        writer.Put(Stoop);
        writer.Put(Station);
        writer.Put(StationBoard);
        writer.Put(AimYaw);
        writer.Put(AimPitch);
        writer.Put(SwapTo);
        writer.Put((byte)HandlingStep);
        writer.Put(MuzzleDirection != Vector3.Zero);
        if (MuzzleDirection != Vector3.Zero)
        {
            writer.Put(MuzzleOffset.X); writer.Put(MuzzleOffset.Y); writer.Put(MuzzleOffset.Z);
            writer.Put(MuzzleDirection.X); writer.Put(MuzzleDirection.Y); writer.Put(MuzzleDirection.Z);
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        MoveX = reader.GetFloat();
        MoveY = reader.GetFloat();
        Buttons = (PlayerButtons)reader.GetUInt();
        Stoop = reader.GetFloat();
        Station = reader.GetUInt();
        StationBoard = reader.GetBool();
        AimYaw = reader.GetFloat();
        AimPitch = reader.GetFloat();
        SwapTo = reader.GetSByte();
        HandlingStep = (FirearmStep)reader.GetByte();
        MuzzleOffset = MuzzleDirection = default;
        if (reader.GetBool())
        {
            MuzzleOffset = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
            MuzzleDirection = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        }
    }
}

