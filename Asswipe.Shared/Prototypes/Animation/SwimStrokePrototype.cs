using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>A swimming stroke (<c>- type: swimStroke</c>): poses that follow each other round and round.</summary>
public sealed class SwimStrokePrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>How long it takes to go round (s), or how far one gets by it (m) when that is over 0.</summary>
    public float Seconds = 1.5f, Metres;
    /// <summary>How much higher the body lies than it stands (m), and how far short of lying flat it stays (degrees).</summary>
    public float Lift, Short;
    /// <summary>In the order that they come.</summary>
    public List<SwimKey> Keys = [];

    /// <summary>The two keys that a place of the way round (0..1) is between, and how far it is from the first to the second.</summary>
    public (int From, int To, float Share) At(float phase)
    {
        int last = Keys.Count - 1, from = Keys.FindLastIndex(k => k.At <= phase);
        if (from < 0) (from, phase) = (last, phase + 1f);
        int to = from == last ? 0 : from + 1;
        float span = Keys[to].At - Keys[from].At + (from == last ? 1f : 0f);
        float share = Math.Clamp((phase - Keys[from].At) / MathF.Max(span, 1e-3f), 0f, 1f);
        return (from, to, share * share * (3f - 2f * share));
    }
}

/// <summary>A pose of a stroke, and the share of the way round (0..1) at which it is reached.</summary>
public sealed class SwimKey
{
    public ProtoId<PosePrototype> Pose;
    public float At;
}
