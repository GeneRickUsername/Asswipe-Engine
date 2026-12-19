using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// A scripted evasive move that owns the body for a moment (<see cref="CombatMovementComponent.Maneuver"/>): the movement
/// system drives its path, evasion frames and crouch target; the client's ManeuverAnimationSystem poses it.
/// </summary>
public enum Maneuver : byte
{
    None = 0,
    /// <summary>
    /// A low ground roll (Overgrowth-style): Ctrl pressed while running, rolling the way the keys push (or the way the
    /// body is going). One or more turns along the ground at the current speed; holding Ctrl through the end comes out of it in a crouch (sneak),
    /// otherwise standing. Posed from two keyframes, an over-the-head tuck and a side tuck, mixed by the roll's angle to the
    /// body, with the tucked body kept on the floor.
    /// </summary>
    Roll,
    /// <summary>
    /// Ctrl pressed in the air: a flip in the direction the keys push (forward, back, to either side or anything between;
    /// with no key, the way it is flying), with extra air control to adjust the landing. It winds up (anticipation), spins
    /// tucked into the Flip pose, then slows as it opens back out into the jump pose. It finishes upright for a landing on the feet (crouched if Ctrl is still held); touching down
    /// mid-turn finishes the turn as a ground roll.
    /// </summary>
    AirFlip,
    /// <summary>
    /// The combat leap: space with a side key in a fight, a quick hop to that side that gets out of a lost bind or
    /// away from a blow. It is the player's own move, with evasion frames, and a short recovery after it.
    /// </summary>
    Leap,
}

