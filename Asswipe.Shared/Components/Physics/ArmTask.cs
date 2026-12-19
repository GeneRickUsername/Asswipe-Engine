using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>What one arm is doing for the balance.</summary>
public enum ArmTask : byte
{
    None,
    /// <summary>Priority 1: pressing the wound (the existing wound-pressing IK keeps the hand).</summary>
    Wound,
    /// <summary>Priority 2: reaching for, or holding, something solid.</summary>
    Grab,
    /// <summary>Priority 3: thrown out opposite the pelvis' spin (centroidal angular momentum).</summary>
    CounterBalance,
    /// <summary>Priority 3, falling: reaching for where the body will hit the ground.</summary>
    Brace
}

