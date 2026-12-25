using System.Numerics;

namespace Asswipe.Shared.Components.Movement;

/// <summary>What a controller (player input or AI) asks for this frame. Edge-triggered fields are cleared after use.</summary>
public struct MovementIntent
{
    /// <summary>X: along-track (lane) or turn (tank, +X = turn right). Y: lane up/down (lane) or forward/back (tank).</summary>
    public Vector2 Move;
    public bool Run;
    public bool Jump;
    /// <summary>Held crouch.</summary>
    public bool Duck;
    /// <summary>
    /// Ctrl (held), Overgrowth-style: pressed while running, a ground roll; held while standing or walking, a crouch (sneak
    /// when moving); pressed in the air, a flip; held through a roll's end or a landing, come out crouched; pressed (or any
    /// movement) while knocked down, pop back up and roll clear.
    /// </summary>
    public bool Roll;
    /// <summary>Grab on, held: the hands catch a ledge, or hold on to what is in reach while floating.</summary>
    public bool Grip;
    /// <summary>How far down (0..1) to crouch for work at some height: 0 = stand, 1 = a full crouch.</summary>
    public float Stoop;
    /// <summary>The body turns to where it looks, not where it goes, as in front of a machine.</summary>
    public bool FaceLook;
}

