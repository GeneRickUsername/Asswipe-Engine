using System.Numerics;
using Asswipe.Client.Context;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Ocean;
using Asswipe.Shared.Systems.Ocean;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Has loose things and limp bodies float: before each physics step every part of them that is under water is pushed up by the water it displaces and
/// slowed by the rest. Near the camera they ride the waves that are drawn, and farther away the sea is flat for them.
/// </summary>
public sealed class BuoyancySystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SeaSystem _sea = default!;

    /// <summary>What lies still on the water is looked at again this often (s), for waves to reach it.</summary>
    private const float Rouse = 0.5f;

    private readonly List<FloatPart> _parts = [];
    private readonly HashSet<BodyHandle> _afloat = [], _wet = [];
    private float _rested;

    /// <summary>What went into the water since these were last cleared: where, how fast (m/s, against the water) and how heavy (kg). WaterSoundSystem clears them.</summary>
    public List<(Vector3D<double> Place, float Speed, float Mass)> Splashes { get; } = [];
    /// <summary>More of them than this in a frame would sound the same.</summary>
    private const int MostSplashes = 32;

    /// <summary>Bodies that were in the water in the last step.</summary>
    public int InWater => _wet.Count;
    public bool IsWet(BodyHandle body) => _wet.Contains(body);

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() => _physics.Stepping += Step;

    public override void Update(float deltaTime)
    {
        _rested += deltaTime;
        if (_rested < Rouse) return;
        _rested = 0f;
        var bodies = _physics.Simulation.Bodies;
        _afloat.RemoveWhere(h => !bodies.BodyExists(h));
        var rules = Rules;
        foreach (var handle in _afloat)
            if (!bodies[handle].Awake && Waves(rules, bodies[handle].Pose.Position)) _physics.Simulation.Awakener.AwakenBody(handle);
    }

    public BuoyancyRulesPrototype Rules => Proto.TryIndex<BuoyancyRulesPrototype>(BuoyancyRulesPrototype.DefaultId) ?? new BuoyancyRulesPrototype();

    private bool Waves(BuoyancyRulesPrototype rules, Vector3 at) => (_physics.Places.Out(at) - RenderFrameContext.Eye).LengthSquared < rules.WaveReach * rules.WaveReach;

    private void Step(float dt)
    {
        _wet.Clear();
        if (!_sea.Any) return;
        var (bodies, rules) = (_physics.Simulation.Bodies, Rules);
        ref var active = ref bodies.ActiveSet;
        for (int i = 0; i < active.Count; i++)
        {
            var handle = active.IndexToHandle[i];
            var body = bodies[handle];
            if (body.Kinematic || _physics.CollisionGroups.IsProxy(handle) || !Float(body, handle, rules, dt)) _afloat.Remove(handle);
            else
            {
                if (_afloat.Add(handle) && Splashes.Count < MostSplashes)
                {
                    var place = _physics.Places.Out(body.Pose.Position);
                    if (_sea.At(place, Waves(rules, body.Pose.Position)) is { } sea) Splashes.Add((place, -Vector3.Dot(body.Velocity.Linear - sea.Speed, sea.Up), 1f / body.LocalInertia.InverseMass));
                }
                _wet.Add(handle);
            }
        }
    }

    private bool Float(BodyReference body, BodyHandle handle, BuoyancyRulesPrototype rules, float dt)
    {
        Vector3 middle = body.Pose.Position;
        var place = _physics.Places.Out(middle);
        if (_sea.At(place, false) is not { } sea) return false;
        var box = body.BoundingBox;
        float size = (box.Max - box.Min).Length();
        bool waves = Waves(rules, middle);
        if (sea.Over > size + (waves ? _sea.WavesOf(sea.Planet).Spectrum.SignificantHeight : 0f)) return false;

        _parts.Clear();
        FloatShapes.Cut(_physics.Simulation.Shapes, body.Collidable.Shape, Vector3.Zero, body.Pose.Orientation, sea.Up, _parts);
        float whole = 0f, mass = 1f / body.LocalInertia.InverseMass;
        foreach (var part in _parts) whole += part.Volume;
        if (whole <= 0f) return false;
        // The colliders of someone's limbs are only about as big as the limbs are.
        float bigger = _physics.CollisionGroups.Get(handle) != 0 ? mass / rules.Body / whole : 1f;
        var pull = _physics.GravityCallbacks.GravityAt(place);
        bool wet = false;
        var (linear, angular) = (body.Velocity.Linear, body.Velocity.Angular);
        Vector3 push = default, twist = default;
        foreach (var part in _parts)
        {
            if (_sea.At(place + part.At.ToDouble(), waves) is not { } here || here.Over >= part.Reach) continue;
            wet = true;
            Vector3 moves = linear + Vector3.Cross(angular, part.At) - here.Speed;
            var by = Buoyancy.Push(rules, here.Over, moves, pull, mass * part.Volume / whole, part.Volume * bigger, part.Reach, dt);
            push += by;
            twist += Vector3.Cross(part.At, by);
        }
        if (!wet) return false;
        body.ApplyLinearImpulse(push);
        body.ApplyAngularImpulse(twist);
        return true;
    }
}
