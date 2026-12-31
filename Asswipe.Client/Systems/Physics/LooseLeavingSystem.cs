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
    private readonly List<(Entity Body, int To)> _crossing = [];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // after ShipBoardingSystem

    public override void Update(float deltaTime)
    {
        if (!_spaces.Map.Several) return;
        _crossing.Clear();
        Core.World.Query(in Loose, (Entity e, ref RigidBodyComponent body, ref TransformComponent t) =>
        {
            if (!body.IsCreated || body.MotionKind != RigidBodyMotionKind.Dynamic) return;
            int here = _spaces.SlotAt(t.Position);
            int to = _ships.Aboard(t.Position, t.Position);
            if (to != here) _crossing.Add((e, to));
        });
        foreach (var (e, to) in _crossing)
        {
            var from = e.Get<TransformComponent>().Position;
            int slot = _spaces.SlotAt(from);
            if (!_ships.Between(slot, to, out var pose)) continue;
            var there = pose.Of(from);
            bool entering = _ships.Around(to) == slot;
            var velocity = entering ? -Vector3.Transform(_ships.VelocityAt(to, there), pose.TurnFloat) : _ships.VelocityAt(slot, from);
            var spin = entering ? -(_ships.MotionOf(to)?.Turning ?? Vector3.Zero)
                : Vector3.Transform(_ships.MotionOf(slot)?.Turning ?? Vector3.Zero, pose.TurnFloat);
            _spaces.Cross(e, there, pose.TurnFloat, velocity, spin);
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
        _bepu.SetVelocity(handle, new BodyVelocity(ev.Linear(velocity.Linear, (pose.Position - ev.From).ToFloat()), ev.Angular(velocity.Angular)));
    }
}
