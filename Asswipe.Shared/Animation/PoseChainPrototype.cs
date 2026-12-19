using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Animation;

/// <summary>
/// A named pose chain (<c>- type: poseChain</c>, <c>Assets/Prototypes/PoseChains</c>): an ordered list of steps, each with its
/// own travel duration and hold. Played forward the chain blends in from whatever is underneath, through every step, and
/// (unless it loops) back out over <see cref="Return"/>. Played in reverse (<see cref="PoseChainMath.Sample"/> with
/// <c>reverse</c>) the same timeline runs backwards, so a step-forward chain doubles as its backstep. The Animation Editor's
/// sequencer builds, reorders, retimes and saves these.
/// </summary>
public sealed class PoseChainPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the chain was authored on (the editor opens it by default). Informational at runtime.</summary>
    public ProtoId<EntityPrototype> Skeleton = default;

    public List<PoseChainStep> Steps = new();

    /// <summary>Seconds to blend from the last step back out to what is underneath (non-looping chains).</summary>
    public float Return = 0.2f;

    /// <summary>Loop from the last step back to the first (the wrap transition takes the first step's duration).</summary>
    public bool Loop = false;

    /// <summary>Total seconds of one play-through (with the return, or one full lap when looping).</summary>
    [YamlIgnore] public float Length => PoseChainMath.Length(Steps, Loop ? 0f : Return);
}

