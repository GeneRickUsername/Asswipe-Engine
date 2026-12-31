using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems;

/// <summary>Has bounced light traced again round things that move, come or go, since they stand in its way and throw some back.</summary>
public sealed class MovingLightBlockSystem : EntitySystem
{
    [Dependency] private BounceLightSystem _light = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    /// <summary>Something that moves (m) or turns (of a unit vector) less than this since light was last traced round it stands still.</summary>
    private const double Moved = 0.05, Turned = 0.05;
    /// <summary>The same for a car as a whole: metres, and the cosine of half of 2 degrees.</summary>
    private const double CarMoved = 0.25, CarTurned = 0.99985;

    private struct Known
    {
        public Vector3D<double> At, Along, Up;
        public int Space, Look;
        public double NextPose;
    }

    private static readonly QueryDescription Meshes = new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>();

    private readonly Dictionary<Entity, Known> _known = new();
    private readonly List<Entity> _gone = [];
    /// <summary>Where the cars were when light was last traced round them, by the slots of their spaces.</summary>
    private readonly Dictionary<int, (int Around, SpacePose Pose, Vector3 Middle, float Reach)> _cars = new();
    private readonly List<int> _carsGone = [];
    private int _look;
    private double _clock;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Right after BounceLightSystem.</summary>
    public override int Order => -4;

    public override void Update(float deltaTime)
    {
        LookAtCars();
        _look++;
        _clock += deltaTime;
        int seen = 0;
        int disturbs = 0;
        const int MaxDisturbsPerFrame = 8;
        float reach = _light.Pass.Rules.MoverReach;
        Core.World.Query(in Meshes, (Entity e, ref RenderMeshComponent _, ref TransformComponent t) =>
        {
            seen++;
            var world = t.WorldMatrix;
            var (at, along, up) = (world.GetTranslation(), new Vector3D<double>(world.M11, world.M12, world.M13), new Vector3D<double>(world.M21, world.M22, world.M23));
            ref var known = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_known, e, out bool before);
            known.Look = _look;
            bool body = e.Has<SkinnedMeshComponent>();
            // Skip frequent GI probe invalidations for downed/writhing ragdolls on the floor.
            if (before && body && e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
                return;
            // Root motion invalidates immediately. Stagger stationary skinned meshes across light updates.
            if (before && (!body || _clock < known.NextPose) && (at - known.At).LengthSquared < Moved * Moved && (along - known.Along).LengthSquared < Turned * Turned && (up - known.Up).LengthSquared < Turned * Turned) return;
            if (before && disturbs >= MaxDisturbsPerFrame) return;
            if (body)
            {
                double phase = (e.Id & 15) / 16.0;
                known.NextPose = (Math.Floor(_clock * 12 - phase) + 1 + phase) / 12;
            }
            // Where it was is free now.
            if (before && (at - known.At).LengthSquared > reach * reach) { _light.Disturb(known.Space, known.At.ToFloat(), reach, gradual: true); disturbs++; }
            (known.At, known.Along, known.Up, known.Space) = (at, along, up, _spaces.SlotOf(e));
            // Walls of a map only come and go; that they come is told by nobody else.
            _light.Disturb(known.Space, at.ToFloat(), before || !e.Has<MapBrushComponent>() ? reach : e.Get<MapBrushComponent>().Size.Length() * 0.5f + _light.Pass.Rules.WallReach, gradual: before);
            disturbs++;
        });
        if (_known.Count == seen) return;
        _gone.Clear();
        foreach (var (e, known) in _known)
        {
            if (known.Look == _look) continue;
            _gone.Add(e);
            _light.Disturb(known.Space, known.At.ToFloat(), reach, gradual: false);
        }
        foreach (var e in _gone) _known.Remove(e);
    }

    /// <summary>What is aboard a car stays still in the car's own space, so nothing above sees it drive. Yet it stands in the way of other
    /// light outside, and other light comes in.</summary>
    private void LookAtCars()
    {
        foreach (int slot in _ships.Slots)
        {
            var car = _spaces.EntityOf(slot);
            if (car == Entity.Null || !car.Has<CarComponent>() || !car.Has<ShipComponent>()) continue;
            var ship = car.Get<ShipComponent>();
            if (!_ships.Between(slot, ship.Around, out var pose)) continue;
            var now = (ship.Around, pose, pose.Of(_spaces.Map.Middle(slot) + ship.Hull.Center.ToDouble()).ToFloat(), ship.Hull.Half.Length() + _light.Pass.Rules.MoverReach);
            if (_cars.TryGetValue(slot, out var before))
            {
                if (before.Around == ship.Around && Vector3.Distance(before.Middle, now.Item3) < CarMoved && Math.Abs(Quaternion<double>.Dot(before.Pose.Turn, pose.Turn)) > CarTurned) continue;
                // Where it was is free now.
                _light.Disturb(before.Around, before.Middle, before.Reach, gradual: true);
            }
            _cars[slot] = now;
            _light.Disturb(now.Around, now.Item3, now.Item4, gradual: true);
            _light.Pass.Cache.DisturbAll(slot, gradual: true);
        }
        _carsGone.Clear();
        foreach (var (slot, car) in _cars) if (_ships.HullOf(slot) == null) { _light.Disturb(car.Around, car.Middle, car.Reach, gradual: true); _carsGone.Add(slot); }
        foreach (int slot in _carsGone) _cars.Remove(slot);
    }
}
