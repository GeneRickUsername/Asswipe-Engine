using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;

namespace Asswipe.Shared.Definitions.Animation;

public sealed class PoseDefinition
{
    public string Name = string.Empty;
    public float BlendDuration = 0.15f;
    public List<(BoneComponent, TransformComponent)> Bones = new();
}

