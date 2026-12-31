using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Reactions;

/// <summary>Validates loaded reaction definitions; fluid/body reactions run inside body &amp; vessel systems.</summary>
public sealed class ReactionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -141;

    private bool _checked;

    public override void Update(float deltaTime)
    {
        if (_checked) return;
        foreach (string problem in Core.Reactions.Problems) LogWarning(problem);
        _checked = true;
    }
}
