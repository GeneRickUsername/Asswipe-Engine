namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a body throws its arms and bends its knees while it stumbles and falls (authored in the entity prototype,
/// <c>- type: FallPoseConfig</c>): the bones it moves, the brace pose, the angles and the timings. The values written here are
/// the fallbacks when a prototype leaves a field out; FallPoseSystem reads everything from the component.
/// </summary>
public struct FallPoseConfigComponent : IComponent
{
    // --- Bones -------------------------------------------------------------------------------------------------
    public string LeftArm = "upper_arm.L";
    public string RightArm = "upper_arm.R";
    public string LeftThigh = "thigh.L";
    public string RightThigh = "thigh.R";
    public string LeftShin = "shin.L";
    public string RightShin = "shin.R";

    // --- Stumbling: arms out wide, knees bent ------------------------------------------------------------------
    /// <summary>Seconds the stumble pose takes to come fully in.</summary>
    public float StumbleBlendTime = 0.12f;
    /// <summary>How far out each arm goes (degrees).</summary>
    public float StumbleArmDegrees = 70f;
    /// <summary>How far the arms windmill about that (degrees), and how fast (rad/s).</summary>
    public float StumbleWaveDegrees = 20f;
    public float StumbleWaveRate = 11f;
    /// <summary>Thigh lift and knee bend while catching the weight (degrees).</summary>
    public float StumbleThighDegrees = 18f;
    public float StumbleShinDegrees = 30f;

    // --- Catching the fall -------------------------------------------------------------------------------------
    /// <summary>The pose blended in falling forward (arms straight out in front).</summary>
    public string CatchPose = "Fall_Brace";
    /// <summary>Seconds the catch holds after a lost stumble or a trip.</summary>
    public float CatchSeconds = 1.2f;
    /// <summary>How far both arms reach back and down falling backward (degrees), and how far they splay out.</summary>
    public float CatchBackDegrees = 75f;
    public float CatchBackSplayDegrees = 15f;
    /// <summary>How far the near arm goes out falling sideways (degrees), and the sideways share below which it stays in.</summary>
    public float CatchSideDegrees = 70f;
    public float CatchSideThreshold = 0.2f;
    /// <summary>Ragdoll muscle the catching arms get at full catch.</summary>
    public float CatchMuscle = 0.55f;
    /// <summary>How fast the catch comes in and goes out (1/s).</summary>
    public float CatchRise = 14f;
    public float CatchFall = 4f;
    /// <summary>The catch holds while the body is moving faster than this (m/s), or for this many seconds regardless.</summary>
    public float CatchMovingSpeed = 0.4f;
    public float CatchMinSeconds = 0.4f;
    /// <summary>How much the catch is scaled up by how awake the body is (clamped to 1).</summary>
    public float CatchAwakeGain = 1.5f;
    /// <summary>The bodies whose offset gives the way the body is falling.</summary>
    public string HipsBody = "hips";
    public string ChestBody = "chest";

    public FallPoseConfigComponent() { }
}
