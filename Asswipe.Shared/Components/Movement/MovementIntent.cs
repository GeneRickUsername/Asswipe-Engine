using System.Numerics;
using YamlDotNet.Serialization;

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
    /// <summary>Block / climb held (right mouse): at a wall the hands grab it and the body climbs; elsewhere it guards.</summary>
    public bool Grip;
}

