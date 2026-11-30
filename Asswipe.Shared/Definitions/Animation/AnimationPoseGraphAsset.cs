using System.Numerics;

namespace Asswipe.Shared.Definitions.Animation;

public sealed class AnimationPoseGraphAsset
{
    public string Id = string.Empty;
    public string EntryPose = string.Empty;
    public List<PoseDefinition> Poses = new();
    public List<AnimationGraphNode> Nodes = new();
}

