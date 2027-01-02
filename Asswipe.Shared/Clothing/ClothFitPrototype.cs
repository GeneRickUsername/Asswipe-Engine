using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Clothing;

/// <summary>
/// How clothing is cut for a kind of body (<c>- type: clothFit</c>): which bones are its limbs, where its waist is, and how fine the cloth is. Also what
/// the workshop starts a new part from.
/// </summary>
public sealed class ClothFitPrototype : IPrototype
{
    public const string DefaultId = "Human";

    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>The mesh that clothing nobody wears is cut for.</summary>
    public string Body = string.Empty;
    public string Hips = string.Empty, Spine = string.Empty, Neck = string.Empty, Head = string.Empty;
    /// <summary>From the shoulder to the wrist, and from the hip to the ankle. Whatever hangs from the last one belongs to the limb.</summary>
    public List<string> LeftArm = new(), RightArm = new(), LeftLeg = new(), RightLeg = new();

    /// <summary>Where the waist is, as a share of the way from the hips to the spine bone.</summary>
    public float Waist = 0.3f;
    /// <summary>Where the middle of the face is, as a share of the way from the head bone to the top of the head.</summary>
    public float Face = 0.165f;
    /// <summary>Where the brow is, on the same way. Helmets are measured from it.</summary>
    public float Brow = 0.55f;
    /// <summary>The longest edge of a triangle of cloth.</summary>
    public float Grain = 0.035f;
    /// <summary>The space between one layer and the next.</summary>
    public float LayerGap = 0.004f;
    /// <summary>The least space between the skin and the cloth.</summary>
    public float SkinGap = 0.002f;
    /// <summary>How far in from an open edge the inside can be seen.</summary>
    public float LiningDepth = 0.18f;
    /// <summary>How flat clothing lies that nobody wears, as a share of its depth.</summary>
    public float FoldedDepth = 0.12f;

    /// <summary>What a new part is like, by the name that the workshop lists it under.</summary>
    public Dictionary<string, SoftPart> Starts = new();
}
