namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Where the procedural block puts its limb (authored in the entity prototype, <c>- type: DefensePoseConfig</c>): the hand
/// or foot is placed so its forearm or shin, not the fist or the foot, lies across the blow's line. The values written here
/// are the fallbacks when a prototype leaves a field out; DefenseAnimationSystem reads everything from the component.
/// </summary>
public struct DefensePoseConfigComponent : IComponent
{
    /// <summary>How far (m) the hand sits above the meeting point (so the forearm's middle is on the blow), and in front.</summary>
    public float ForearmHandRise = 0.13f;
    public float ForearmHandForward = 0.04f;
    /// <summary>How far (m) the foot sits below the meeting point (so the shin's middle is on the blow), and in front.</summary>
    public float ShinFootDrop = 0.2f;
    public float ShinFootForward = 0.06f;
    /// <summary>Lowest the blocking foot goes (m above the root).</summary>
    public float ShinFootMinHeight = 0.12f;
    /// <summary>A held blade shorter than this (m) is no blade: the hand parries.</summary>
    public float MinBladeLength = 0.05f;
    /// <summary>The blade's middle (this fraction of its length back from the hand) is what lies across the blow.</summary>
    public float BladeMidpoint = 0.5f;
    /// <summary>The block pose's own weight stays under this much of the defend weight's smoothstep (1 = all of it).</summary>
    public float PoseBlendScale = 1f;

    /// <summary>The effector and forearm bones, by the side the block is on (+ = the body's left).</summary>
    public string HandLeftBone = "hand.L", HandRightBone = "hand.R", FootLeftBone = "foot.L", FootRightBone = "foot.R";
    public string ForearmLeftBone = "forearm.L", ForearmRightBone = "forearm.R";

    public DefensePoseConfigComponent() { }
}
