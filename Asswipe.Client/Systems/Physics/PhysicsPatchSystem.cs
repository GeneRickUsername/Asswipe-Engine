using System.Numerics;
using Arch.Core;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Client.Context;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>Has the physics engine count from a place near the view, so that bodies on a planet move as finely as ones in the middle of the world.</summary>
public sealed class PhysicsPatchSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GroundSystem _ground = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -1000;

    public override void Update(float deltaTime)
    {
        var rules = Proto.TryIndex<SpaceRulesPrototype>(SpaceRulesPrototype.DefaultId) ?? new SpaceRulesPrototype();
        var (places, eye) = (_physics.Places, RenderFrameContext.Eye);
        places.InSmall ??= at => SpaceMap.IsSmall(_spaces.SlotAt(at));
        places.SmallExtent = _spaces.Map.Extent;
        var up = _ground.Nearest(eye, out var frame) != Entity.Null && (eye - frame.Middle).Length > 1 ? Vector3D.Normalize(eye - frame.Middle).ToFloat() : Vector3.UnitY;
        places.MoveTo(SpacePatch.Middle(places.Origin, eye, rules.Patch, rules.PatchLeave), up);
    }
}
