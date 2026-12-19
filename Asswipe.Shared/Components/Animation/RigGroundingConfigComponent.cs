namespace Asswipe.Shared.Components.Animation;

/// <summary>A body part a roll can touch the floor with, and its thickness (m) around the bone head.</summary>
public struct GroundingContact
{
    public string Bone = "";
    public float Radius;

    public GroundingContact() { }
    public GroundingContact(string bone, float radius) { Bone = bone; Radius = radius; }
}

/// <summary>
/// How a rig stands on the floor (authored in the entity prototype, <c>- type: RigGrounding</c>), for the layers that lower or
/// turn the posed body (foot planting, the guard's height, rolls). The values written here are the fallbacks when a prototype
/// leaves a field out; RigGroundingSystem reads everything from the component.
/// </summary>
public struct RigGroundingConfigComponent : IComponent
{
    /// <summary>Feet whose posed heights are within this much (m) of each other both stand: the body is set to their average
    /// height. Further apart, the lower foot stands and the other stays raised (a lifted lead foot, a kick chamber).</summary>
    public float FootMergeTolerance = 0.1f;
    public string[] FootBones = { "foot.L", "foot.R" };
    public string HipsBone = "hips";
    /// <summary>Hip height (m) is never taken below <see cref="HipFloor"/>; <see cref="HipFallback"/> when the rig has no hips.</summary>
    public float HipFloor = 0.2f, HipFallback = 0.9f;
    /// <summary>Body parts a roll can touch the floor with.</summary>
    public GroundingContact[] RollContacts =
    {
        new("head", 0.11f), new("neck", 0.07f), new("chest", 0.14f), new("spine", 0.13f), new("hips", 0.12f),
        new("upper_arm.L", 0.06f), new("upper_arm.R", 0.06f), new("forearm.L", 0.045f), new("forearm.R", 0.045f),
        new("hand.L", 0.04f), new("hand.R", 0.04f), new("thigh.L", 0.08f), new("thigh.R", 0.08f),
        new("shin.L", 0.055f), new("shin.R", 0.055f), new("foot.L", 0.05f), new("foot.R", 0.05f),
    };

    public RigGroundingConfigComponent() { }
}
