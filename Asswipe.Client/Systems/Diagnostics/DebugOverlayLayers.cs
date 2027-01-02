namespace Asswipe.Client.Systems.Diagnostics;

/// <summary>What the in-game debug overlay draws (console: <c>overlay</c>).</summary>
[Flags]
public enum DebugOverlayLayers
{
    None = 0,
    /// <summary>Bone-to-parent links of every rig.</summary>
    Skeleton = 1 << 0,
    /// <summary>Each IK chain: effector bone to its target, the target marker, and a tick for a target rotation.</summary>
    Ik = 1 << 1,
    /// <summary>Aim: shoulder to what the crosshair is on.</summary>
    Aim = 1 << 2,
    /// <summary>Lane tracks (every lane's centre line and the track ends) and free-roam zones.</summary>
    Lanes = 1 << 3,
    /// <summary>Where airborne characters will land (ballistic path from their velocity).</summary>
    Trajectory = 1 << 4,
    /// <summary>Combat limb sweeps: each cast as a capsule (red when it struck something), fading out over about half a second.</summary>
    Sweeps = 1 << 5,
    /// <summary>Second-order dynamics: the soft bones' tips and each fighter's weapon spring (the parry knock): the pose's point (dot),
    /// the spring's point (dot), the lag between and a trail.</summary>
    Springs = 1 << 6,
    /// <summary>Strike targets: a point where each fighter's current blow is aiming (the vital spot), joined to the striking hand or foot.</summary>
    Strikes = 1 << 8,
    /// <summary>Each armed fighter's blade as the contact test sees it (grip to tip, with its radius), lit red while it crosses another blade.</summary>
    Blades = 1 << 9,
    Click = 1 << 10,
    /// <summary>Where the sound rays bounce, and each playing sound's echoes.</summary>
    Sound = 1 << 11,
    Firearm = 1 << 12,
    /// <summary>Unified mass-weighted Center of Mass, ground plumb line, foot support polygon, and CoM velocity vector.</summary>
    Com = 1 << 13,
    /// <summary>Unified Fall/Get-Up recovery phase halo, AirborneHold/HeldDown flags, standing strength, and gravity scaling.</summary>
    Recovery = 1 << 14,
    /// <summary>Weapon recoil &amp; handling: bore-over-grip lever arm, live rise/yaw/roll/hop vectors, weapon mass &amp; 1H/2H grip.</summary>
    Recoil = 1 << 15,
    /// <summary>Procedural animation &amp; roll overlay: CoM plumb line, hip-knee-foot alignment, pinned feet, elbow/knee poles, roll arch/spin axis &amp; head clearance.</summary>
    Anim = 1 << 16,
    /// <summary>Bepu physics static &amp; dynamic collision wireframes (tree trunk capsules, boulder hulls/spheres, boxes, character bodies; toggle with F10 or 'overlay colliders').</summary>
    Colliders = 1 << 17,
    /// <summary>Skeletal foliage wind-bone hierarchy (trunk -> primary branch -> twig live wind sway + pivot joints; toggle with F9 or 'overlay foliage').</summary>
    Foliage = 1 << 18,
    All = Firearm | Click | Skeleton | Ik | Aim | Lanes | Trajectory | Sweeps | Springs | Strikes | Blades | Sound | Com | Recovery | Recoil | Anim | Colliders | Foliage,
}

