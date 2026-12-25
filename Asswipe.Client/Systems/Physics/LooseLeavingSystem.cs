using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Space;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Gives loose things that fall, float or are blown out of a ship or a car to the space around it, with the speed they really have. Otherwise nothing out there would be solid
/// for them. ShipBoardingSystem does the same for people.
/// </summary>
public sealed class LooseLeavingSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Loose = new QueryDescription().WithAll<RigidBodyComponent, TransformComponent>().WithNone<ParentComponent>();
    private readonly List<Entity> _leaving = [];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // after ShipBoardingSystem

    public override void Update(float deltaTime)
    {
        if (!_spaces.Map.Several) return;
        _leaving.Clear();
        Core.World.Query(in Loose, (Entity e, ref RigidBodyComponent body, ref TransformComponent t) =>
        {
            if (!body.IsCreated || body.MotionKind != RigidBodyMotionKind.Dynamic) return;
            int slot = _spaces.SlotAt(t.Position), around = _ships.Around(slot);
            if (around >= 0 && _ships.Aboard(t.Position, t.Position) == around) _leaving.Add(e);
        });
        foreach (var e in _leaving)
        {
            var from = e.Get<TransformComponent>().Position;
            int slot = _spaces.SlotAt(from);
            if (_ships.Between(slot, _ships.Around(slot), out var pose)) _spaces.Cross(e, pose.Of(from), pose.TurnFloat, _ships.VelocityAt(slot, from));
        }
    }

    /// <summary>Its body in the simulation goes along to another space.</summary>
    [Event]
    public void OnCrossed(Entity<RigidBodyComponent> thing, ref SpaceCrossedEvent ev)
    {
        if (!thing.Comp.IsCreated || thing.Comp.MotionKind != RigidBodyMotionKind.Dynamic) return;
        var handle = thing.Comp.Handle;
        var (pose, velocity) = (_bepu.GetPose(handle), _bepu.GetVelocity(handle));
        _bepu.Teleport(handle, new WorldPose(ev.To + Vector3.Transform((pose.Position - ev.From).ToFloat(), ev.Turn).ToDouble(), Quaternion.Normalize(ev.Turn * pose.Orientation)));
        _bepu.SetVelocity(handle, new BodyVelocity(Vector3.Transform(velocity.Linear, ev.Turn) + ev.Added, Vector3.Transform(velocity.Angular, ev.Turn)));
    }
}
