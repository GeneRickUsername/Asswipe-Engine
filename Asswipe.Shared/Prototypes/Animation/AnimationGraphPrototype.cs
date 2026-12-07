using Asswipe.Shared.Definitions.Animation;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>
/// Trigger-driven pose graph (<c>- type: animationGraph</c>). Nodes and transitions reference cached
/// <see cref="PosePrototype"/>s by id; nothing is loaded from disk at runtime.
/// </summary>
public sealed class AnimationGraphPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public ProtoId<PosePrototype> EntryPose;
    public List<AnimationGraphNode> Nodes = new();

    public AnimationGraphNode? FindNode(ProtoId<PosePrototype> pose)
    {
        foreach (var node in Nodes)
            if (node.Pose.Equals(pose)) return node;
        return null;
    }
}
