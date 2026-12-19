namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig keeps its posed body out of nearby walls (authored in the entity prototype, <c>- type: WallAvoidConfig</c>): the
/// rays that find the faces, how close a joint may come, and how far the body may lean or shift to clear them. The values
/// written here are the fallbacks when a prototype leaves a field out; WallAvoidAnimationSystem reads everything from the component.
/// </summary>
public struct WallAvoidConfigComponent : IComponent
{
    /// <summary>How close a joint may come to a wall face (m): about a limb's thickness.</summary>
    public float BoneClearance = 0.08f;
    /// <summary>Largest lean back (degrees) and largest shift (m) the correction uses.</summary>
    public float MaxLean = 35f, MaxShift = 0.25f;
    /// <summary>Heights (m up the body) the rays round it start at, how many rays go round, and how far they reach (m).</summary>
    public float[] RayHeights = { 0.45f, 1.1f, 1.6f };
    public int RayCount = 8;
    public float RayLength = 1.0f;
    /// <summary>A hit whose normal is more up or down than this (dot with up) is a floor or ceiling, not a wall.</summary>
    public float MaxFloorDot = 0.7f;
    /// <summary>Two hits whose normals agree beyond <see cref="SameNormalDot"/> and lie within <see cref="SamePlaneDistance"/> (m) of one plane are one face.</summary>
    public float SameNormalDot = 0.97f, SamePlaneDistance = 0.05f;
    /// <summary>A joint under this height (m) never leans back (it would be the feet's own floor), and a lean is at most asin of this much of the joint height over the penetration.</summary>
    public float MinLeanJointHeight = 0.3f, MaxLeanSin = 0.9f;
    /// <summary>A hand this much (m) past the clearance is left to the key.</summary>
    public float HandSlack = 0.04f;

    /// <summary>Bones leaning back from the face, and bones only shifted out of it.</summary>
    public string[] UpperBones = { "spine", "chest", "neck", "head", "shoulder.L", "shoulder.R", "upper_arm.L", "upper_arm.R" };
    public string[] LowerBones = { "hips", "thigh.L", "thigh.R", "shin.L", "shin.R", "foot.L", "foot.R", "forearm.L", "forearm.R" };
    public string[] HandBones = { "hand.L", "hand.R" };

    public WallAvoidConfigComponent() { }
}
