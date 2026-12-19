using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;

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
    All = Skeleton | Ik | Aim | Lanes | Trajectory | Sweeps | Springs | Strikes | Blades,
}

