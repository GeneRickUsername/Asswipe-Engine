namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// How a rig without legs drags itself along on its arms, and how it hops on one leg (<c>- type: CrawlPoseConfig</c>). The
/// values written here are the fallbacks when a prototype leaves the component out.
/// </summary>
public struct CrawlPoseConfigComponent : IComponent
{
    /// <summary>How high (m) the hips lie, and how far (degrees) the trunk points up from the ground.</summary>
    public float HipHeight = 0.14f;
    public float TrunkDegrees = 14f;
    /// <summary>How far the neck bends back (degrees) to look ahead.</summary>
    public float NeckDegrees = 45f;
    /// <summary>The arms' stroke: how far below straight ahead (degrees) a hand reaches, and pulls to, and the metres one stroke carries.</summary>
    public float ReachDegrees = 15f, PullDegrees = 80f;
    public float StrokeLength = 0.5f;
    /// <summary>How far out (degrees) the arms are held.</summary>
    public float ArmsOutDegrees = 22f;

    /// <summary>How high (m) a hop lifts the body, and how much of the way under the body (0..1) the last foot stands.</summary>
    public float HopHeight = 0.1f;
    public float HopFootUnder = 0.8f;

    public string Neck = "neck", Trunk = "chest", Hips = "hips";
    public string ArmL = "upper_arm.L", ArmR = "upper_arm.R", HandL = "hand.L", HandR = "hand.R";

    public CrawlPoseConfigComponent() { }
}
