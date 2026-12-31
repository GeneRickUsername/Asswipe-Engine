using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Client.Context;

namespace Asswipe.Systems.Physics;

/// <summary>Has the physics engine count from a place near the view, so that bodies on a planet move as finely as ones in the middle of the world.</summary>
public sealed class PhysicsPatchSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -1000;

    public override void Update(float deltaTime)
    {
        var rules = Proto.TryIndex<SpaceRulesPrototype>(SpaceRulesPrototype.DefaultId) ?? new SpaceRulesPrototype();
        _physics.Places.MoveTo(SpacePatch.Middle(_physics.Places.Origin, RenderFrameContext.Eye, rules.Patch, rules.PatchLeave));
    }
}
