namespace Asswipe.Shared.Components.Movement;

/// <summary>Active procedural phase of the Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll -> Gymnast Hand-Push Exit pipeline (Stage 2).</summary>
public enum RollStyle : byte
{
    None = 0,
    /// <summary>Feet keep walking/driving along travel direction until speed &amp; push-off launch the forward dive-leap.</summary>
    WalkDrive,
    /// <summary>Low athletic forward dive-leap through the air, arms reaching out to spot &amp; catch the floor.</summary>
    DiveLeap,
    /// <summary>Hands catch the floor and elbows flex eccentrically, redirecting linear momentum into the diagonal shoulder/feet roll.</summary>
    HandCatch,
    /// <summary>Continuous shoulder-to-hip-to-feet roll (360-deg smooth blend: parkour diagonal / horizontal arm-wrap / backward roll).</summary>
    Tucked,
    /// <summary>Gymnast hand-push block &amp; airborne parabolic vault leap when getting up / releasing from an upside-down position.</summary>
    HandPushLeap,
}

/// <summary>Phase of the effector-driven somersault-to-handstand &amp; balance maneuver (H key / `handstand`).</summary>
public enum HandstandPhase : byte
{
    None = 0,
    /// <summary>Feet pinned behind while body arches forward and plants both hands on world floor targets.</summary>
    ArchPlant,
    /// <summary>Hands pinned on floor while hips swing overhead and legs somersault/kick up into vertical handstand.</summary>
    KickUp,
    /// <summary>Inverted on pinned hands with active 2D inverted-pendulum CoM balance (hips &amp; scissoring legs counter-balance).</summary>
    Balancing,
    /// <summary>Reverse somersault down onto feet while hands stay planted until touchdown, then push back upright.</summary>
    Exit,
}

/// <summary>
/// A scripted evasive move that owns the body for a moment (<see cref="CombatMovementComponent.Maneuver"/>): the movement
/// system drives its path, evasion frames and crouch target; ProceduralAnimationSystem poses it procedurally.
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

