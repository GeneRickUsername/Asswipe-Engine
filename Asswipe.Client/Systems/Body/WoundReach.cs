using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>Where on the body a wound is, for how it is held.</summary>
public enum WoundRegion : byte
{
    /// <summary>Head, neck and trunk: held with both hands.</summary>
    Trunk,
    /// <summary>An arm: held by the other hand, the hurt arm tucked in to the body.</summary>
    Arm,
    /// <summary>A leg: the character bends over to hold it with both hands.</summary>
    Leg,
}

/// <summary>
/// Which hands can hold a wound. An arm cannot hold a wound on itself, and an arm too hurt to work
/// (<see cref="UsableArmFunction"/>) holds nothing. A wound no hand can reach cannot be pressed: it bleeds on.
/// </summary>
public static class WoundReach
{
    /// <summary>An arm working less than this (LimbConditionComponent.Function) cannot hold a wound.</summary>
    public static float UsableArmFunction = 0.3f;
    /// <summary>How hard one hand presses a trunk or leg wound that wants two (a hand on an arm wound is enough).</summary>
    public static float OneHandPress = 0.7f;

    public static WoundRegion RegionOf(string bone) => LimbConditionComponent.LimbOf(bone) switch
    {
        Limb.ArmL or Limb.ArmR => WoundRegion.Arm,
        Limb.LegL or Limb.LegR => WoundRegion.Leg,
        _ => WoundRegion.Trunk,
    };

    /// <summary>The arm works well enough to hold a wound.</summary>
    public static bool ArmFree(Entity rig, Limb arm) =>
        !rig.IsAlive() || !rig.Has<LimbConditionComponent>() || rig.Get<LimbConditionComponent>().Function(arm) >= UsableArmFunction;

    /// <summary>
    /// The hands that hold a wound on <paramref name="bone"/>: the other arm for an arm wound, both arms for the trunk,
    /// the head or a leg; less any arm too hurt to work. None: no hand can hold it.
    /// </summary>
    public static ClutchHands HandsFor(Entity rig, string bone)
    {
        bool left = ArmFree(rig, Limb.ArmL), right = ArmFree(rig, Limb.ArmR);
        return LimbConditionComponent.LimbOf(bone) switch
        {
            Limb.ArmL => right ? ClutchHands.Right : ClutchHands.None,
            Limb.ArmR => left ? ClutchHands.Left : ClutchHands.None,
            _ => (left ? ClutchHands.Left : ClutchHands.None) | (right ? ClutchHands.Right : ClutchHands.None),
        };
    }

    /// <summary>How hard those hands can press it (0..1): full with the hands it wants, less with one of two, none without.</summary>
    public static float PressOf(ClutchHands hands, WoundRegion region) =>
        hands == ClutchHands.None ? 0f : region == WoundRegion.Arm || hands == ClutchHands.Both ? 1f : OneHandPress;

    /// <summary>How hard <paramref name="rig"/> can press a wound on <paramref name="bone"/> (0 when no hand can).</summary>
    public static float PressOf(Entity rig, string bone) => PressOf(HandsFor(rig, bone), RegionOf(bone));
}
