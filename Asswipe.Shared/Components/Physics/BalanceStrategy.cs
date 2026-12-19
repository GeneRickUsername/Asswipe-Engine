using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>
/// Pratt &amp; Goswami (2006), Section III: what the balance does about where the Capture Point is.
/// </summary>
public enum BalanceStrategy : byte
{
    /// <summary>Not balancing (animated, or down on the floor).</summary>
    Off,
    /// <summary>The Capture Point is inside the Base of Support: posture and centre-of-pressure modulation, no step.</summary>
    Posture,
    /// <summary>Outside the Base of Support but inside the swing leg's reach: one catch step onto it.</summary>
    CatchStep,
    /// <summary>Beyond a single step's reach: it keeps stepping toward it, as many steps as it takes.</summary>
    Stepping,
    /// <summary>Recovery is physically impossible: it collapses (no balance, no IK, servos all but off).</summary>
    Collapsed
}

