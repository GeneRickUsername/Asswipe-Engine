using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Space;

/// <summary>How spaces lie next to each other (<c>- type: spaceRules</c>).</summary>
public sealed class SpaceRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Between the middles of two spaces (m).</summary>
    public double Apart = 8000;

    /// <summary>Physics counts from the middle of the patch the view is in: how wide a patch is (m), and how many widths from its middle the view may
    /// get before the next one takes over (over 0.5, so that walking along an edge doesn't switch all the time).</summary>
    public double Patch = 1024;
    public double PatchLeave = 0.75;

    /// <summary>How near (m) someone comes to a stamped level, or to the ground of a moon, before it is loaded.</summary>
    public double StampWake = 800, MoonWake = 3000;
    /// <summary>How many levels deep stamps in stamped levels go.</summary>
    public int StampDepth = 4;
    /// <summary>How far (m) the box of a satellite goes past what is in it, so that someone who stands on its roof is aboard.</summary>
    public float StampMargin = 3f;
}
