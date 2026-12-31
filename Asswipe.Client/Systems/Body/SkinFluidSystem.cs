using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Particles;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Fluids between bodies. A falling drop lands on the first skin in its way (<see cref="Catch"/>) and runs on from there, and
/// where two bodies touch, what runs down one goes over to the other (<see cref="BloodFlowPass.SetContacts"/>). Only bodies
/// that something runs on are looked at, and only those near them. What leaves one body is what arrives on the other.
/// Armor has no damage texture, so fluids run under it.
///
/// PostPhysics / 49: the bones are posed.
/// </summary>
public sealed class SkinFluidSystem : EntitySystem
{
    [Dependency] private BodyDamageSystem _skin = default!;
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private ParticleSystem _particles = default!;
    [Dependency] private Asswipe.Systems.Physics.RagdollSystem _ragdolls = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>A body as it is in this frame. Its hit shapes are only put in their places when something is near it.</summary>
    private sealed class Shape
    {
        public Entity Body;
        public Dictionary<string, Entity> Bones = null!;
        public int Frame;
        public bool Built;
        public double RefreshAt;
        public readonly List<BloodFlowPass.Contact> Contacts = new(BloodFlowPass.MaxContacts);
        public RagdollProfilePrototype Profile = null!;
        public Vector3D<double> Root;
        public Vector3 Low = new(float.MaxValue), High = new(float.MinValue);

        public bool Near(Vector3D<double> point, float radius)
        {
            var p = (point - Root).ToFloat();
            return Vector3.DistanceSquared(p, Vector3.Clamp(p, Low, High)) <= radius * radius;
        }
        public List<(BoneColliderDefinition Collider, ColliderPose Pose, float Radius)> Parts = new();
    }

    private struct Landing
    {
        public Entity Body;
        public string Fluid;
        public Vector3D<double> At;
        public float Litres;
    }

    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private readonly List<Shape> _shapes = new();
    private readonly List<Landing> _landings = new();
    private readonly List<(Vector3D<double> At, float Gap)> _places = new();
    private readonly List<BloodFlowPass.Contact> _contacts = new();
    private bool _known;
    public int ContactBudget { get; set; } = 5;
    private readonly List<Shape> _wet = new();
    private double _clock;
    private int _frame;
    private readonly Dictionary<Entity, Shape> _byBody = new();
    private readonly List<Entity> _removed = new();
    private readonly Dictionary<(double, double, double), List<Shape>> _cells = new();
    private readonly Stack<List<Shape>> _pool = new();
    private readonly List<Shape> _nearby = new();
    private double CellWidth => Math.Max(0.1, 2.0 * Rules.BodyReach);

    private (double, double, double) Cell(Vector3D<double> p) =>
        (Math.Floor(p.X / CellWidth), Math.Floor(p.Y / CellWidth), Math.Floor(p.Z / CellWidth));

    private List<Shape> Nearby(Vector3D<double> p, float reach)
    {
        Shapes();
        // Small groups are cheaper to scan than 27 hash lookups. Long rays need a wider search.
        if (_shapes.Count < 16 || reach > CellWidth) return _shapes;
        var (x, y, z) = Cell(p);
        _nearby.Clear();
        for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
                for (int k = -1; k <= 1; k++)
                    if (_cells.TryGetValue((x + i, y + j, z + k), out var list)) _nearby.AddRange(list);
        return _nearby;
    }

    /// <summary>Off: drops fall past bodies, and nothing goes from one to another.</summary>
    public bool Enabled { get; set; } = true;
    public SkinFluidRulesPrototype Rules { get; private set; } = new();

    /// <summary>What landed on skin so far, and the places where bodies touch now (tests, debug).</summary>
    public float LitresLanded { get; private set; }
    public int Touches { get; private set; }

    public override void Update(float deltaTime)
    {
        Rules = Proto.TryIndex<SkinFluidRulesPrototype>(SkinFluidRulesPrototype.DefaultId) ?? Rules;
        _known = false;
        _clock += deltaTime;
        _frame++;
        if ((_frame & 63) == 0)
        {
            _removed.Clear();
            foreach (var (e, shape) in _byBody)
                if (shape.Frame != _frame - 1) _removed.Add(e);
            foreach (var e in _removed) _byBody.Remove(e);
        }
        Touches = 0;
        if (!Enabled) return;
        // In large multi-faction battles (> 8 wet bodies or > 24 active ragdolls), skip expensive CPU mesh-skinning fluid landings
        // and body-to-body fluid transfer (ballistic blood decals, blood particles, and wound bleeds remain active).
        if (_skin.WetBodies.Count > 8 || _ragdolls.Instances.Count > 24)
        {
            _landings.Clear();
            return;
        }
        Land();
        _wet.Clear();
        if (_skin.WetBodies.Count == 0) return;
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool hasCam = eye != default;
        bool crowd = _skin.WetBodies.Count > 16;
        double fluidRangeSq = crowd ? 6.0 * 6.0 : 18.0 * 18.0;
        bool anyNear = false;
        foreach (var body in _skin.WetBodies)
        {
            if (!hasCam || !body.IsAlive() || !body.Has<TransformComponent>()
                || (body.Get<TransformComponent>().Position - eye).LengthSquared <= fluidRangeSq)
            {
                anyNear = true;
                break;
            }
        }
        if (!anyNear) return;
        Shapes();
        foreach (var body in _skin.WetBodies)
            if (_byBody.TryGetValue(body, out var shape) && shape.Frame == _frame
                && (!hasCam || (shape.Root - eye).LengthSquared <= fluidRangeSq))
                _wet.Add(shape);
        // Oldest deadlines first even when a frame takes longer than the refresh interval.
        _wet.Sort(static (a, b) => a.RefreshAt.CompareTo(b.RefreshAt));
        int budget = crowd ? 1 : (_shapes.Count > 8 ? Math.Min(2, Math.Max(1, ContactBudget)) : Math.Max(1, ContactBudget));
        int touchLimit = crowd ? Math.Min(_wet.Count, budget) : _wet.Count;
        for (int i = 0; i < touchLimit; i++) Touch(_wet[i], i < budget);
    }

    // ------------------------------------------------------------------ falling drops

    /// <summary>Takes a drop that went from one point to another if skin was in its way. The body it came from is not in its way at first.</summary>
    public bool Catch(Vector3D<double> from, Vector3D<double> to, Vector3D<double> start, Entity source, string fluid, float litres)
    {
        if (!Enabled || !_skin.BloodFlow || !(litres > 0f)) return false;
        if (_skin.WetBodies.Count > 8 || _ragdolls.Instances.Count > 24) return false;
        Vector3 way = (to - from).ToFloat();
        float length = way.Length();
        if (length < 1e-6f) return false;
        way /= length;
        bool near = source != Entity.Null && (from - start).LengthSquared < Rules.LeaveDistance * Rules.LeaveDistance;

        float best = length;
        Entity body = Entity.Null;
        Vector3D<double> at = default;
        foreach (var shape in Nearby(from, Rules.BodyReach + length))
        {
            float reach = Rules.BodyReach + length;
            if (near && shape.Body == source || (shape.Root - from).LengthSquared > reach * reach) continue;
            var parts = PartsOf(shape);
            if (!shape.Near(from, best)) continue;
            foreach (var (collider, pose, radius) in parts)
            {
                // Reject short drop segments outside the bone before transforming into bone space.
                float bound = radius + best;
                if ((pose.Center - from).LengthSquared > bound * bound) continue;
                // One that starts inside went in where there is no skin.
                if (!BoneColliderMath.Raycast(collider, pose, from, way, best, out var hit) || hit.Distance <= 1e-5f) continue;
                (best, body, at) = (hit.Distance, shape.Body, hit.Point);
            }
        }
        if (body == Entity.Null || !_skin.IsPaintable(body)) return false;
        Queue(body, fluid, at, litres);
        return true;
    }

    private void Queue(Entity body, string fluid, Vector3D<double> at, float litres)
    {
        LitresLanded += litres;
        for (int i = 0; i < _landings.Count; i++)
        {
            var other = _landings[i];
            if (other.Body != body || other.Fluid != fluid || (other.At - at).LengthSquared > Rules.MergeDistance * Rules.MergeDistance) continue;
            other.Litres += litres;
            _landings[i] = other;
            return;
        }
        _landings.Add(new Landing { Body = body, Fluid = fluid, At = at, Litres = litres });
    }

    private void Land()
    {
        bool crowd = _skin.WetBodies.Count > 16;
        if (crowd && (_frame & 3) != 0)
        {
            if (_landings.Count > 16) _landings.Clear();
            return;
        }
        var eye = crowd ? Asswipe.Client.Context.RenderFrameContext.Eye : default;
        int limit = crowd ? Math.Min(1, Rules.LandingsPerFrame) : (_ragdolls.Instances.Count > 8 ? Math.Min(2, Rules.LandingsPerFrame) : Rules.LandingsPerFrame);
        int count = Math.Min(_landings.Count, limit);
        for (int i = 0; i < count; i++)
        {
            var drop = _landings[i];
            if (crowd && eye != default && (drop.At - eye).LengthSquared > 5.0 * 5.0) continue;
            if (_skin.TryFindSkin(drop.Body, drop.At, out var at) && _skin.AddFluid(drop.Body, at, drop.Fluid, drop.Litres)) continue;
            // The body is gone from there: the drop falls on.
            _particles.Drip(drop.At, drop.Fluid, drop.Litres, drop.Body);
            LitresLanded -= drop.Litres;
        }
        if (crowd && _landings.Count > 16) _landings.Clear();
        else _landings.RemoveRange(0, count);
    }

    // ------------------------------------------------------------------ bodies that touch

    private void Touch(Shape mine, bool refresh)
    {
        var body = mine.Body;
        // The GPU consumes contacts every frame. Resample geometry at 15 Hz, staggered by body.
        if (!refresh || _clock < mine.RefreshAt)
        {
            if (mine.Contacts.Count > 0)
            {
                mine.Contacts.RemoveAll(static c => !SkeletonHierarchy.IsAlive(c.With));
                _skin.SetContacts(body, mine.Contacts);
                Touches += mine.Contacts.Count;
            }
            return;
        }
        double phase = (body.Id & 15) / 16.0;
        mine.RefreshAt = (Math.Floor(_clock * 15 - phase) + 1 + phase) / 15;
        mine.Contacts.Clear();
        _contacts.Clear();
        int checkedNeighbors = 0;
        int maxNeighbors = _skin.WetBodies.Count > 16 ? 4 : int.MaxValue;
        foreach (var other in Nearby(mine.Root, 2f * Rules.BodyReach))
        {
            if (other == mine || (other.Root - mine.Root).LengthSquared > 4f * Rules.BodyReach * Rules.BodyReach || !_skin.IsPaintable(other.Body)) continue;
            if (++checkedNeighbors > maxNeighbors) break;
            _places.Clear();
            var own = PartsOf(mine);
            var theirs = PartsOf(other);
            Vector3 offset = (other.Root - mine.Root).ToFloat();
            Vector3 separation = Vector3.Max(mine.Low - other.High - offset, other.Low + offset - mine.High);
            if (separation.X > Rules.TouchGap || separation.Y > Rules.TouchGap || separation.Z > Rules.TouchGap) continue;
            foreach (var (a, poseA, radiusA) in own)
            {
                if (!other.Near(poseA.Center, radiusA + Rules.TouchGap)) continue;
                foreach (var (b, poseB, radiusB) in theirs)
                {
                    float far = radiusA + radiusB + Rules.TouchGap;
                    if ((poseA.Center - poseB.Center).LengthSquared <= far * far) ColliderTouch.Collect(a, poseA, b, poseB, Rules.TouchGap, Rules.TouchReach, _places);
                }
            }
            foreach (var (at, gap) in _places) _contacts.Add(new BloodFlowPass.Contact(at, Rules.TouchReach, gap, other.Body));
        }
        if (_contacts.Count == 0) return;
        _contacts.Sort((a, b) => a.Gap.CompareTo(b.Gap));
        Touches += _contacts.Count;
        for (int i = 0; i < Math.Min(_contacts.Count, BloodFlowPass.MaxContacts); i++)
            mine.Contacts.Add(_contacts[i]);
        _skin.SetContacts(body, mine.Contacts);
    }

    /// <summary>No point of it is farther from its middle.</summary>
    private static float Size(BoneColliderDefinition def) => def.Shape == ColliderShapeKind.Box
        ? BoneColliderMath.ScaledSize(def).Length() * 0.5f
        : BoneColliderMath.ScaledRadius(def) + (def.Shape == ColliderShapeKind.Sphere ? 0f : BoneColliderMath.ScaledLength(def) * 0.5f);

    // ------------------------------------------------------------------ bodies

    private List<Shape> Shapes()
    {
        if (_known) return _shapes;
        _known = true;
        _shapes.Clear();
        foreach (var bucket in _cells.Values) { bucket.Clear(); _pool.Push(bucket); }
        _cells.Clear();
        bool crowd = _skin.WetBodies.Count > 16;
        var eye = crowd ? Asswipe.Client.Context.RenderFrameContext.Eye : default;
        const double CrowdShapeRangeSq = 7.0 * 7.0;
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent t) =>
        {
            if (crowd && eye != default && (t.Position - eye).LengthSquared > CrowdShapeRangeSq) return;
            if (_damage.ProfileOf(e) is not { Bodies.Count: > 0 } profile) return;
            // PartsOf validates each bone it actually uses. Refresh stale maps on a staggered schedule.
            var bones = _byBody.TryGetValue(e, out var cached) && ((_frame + e.Id) & 31) != 0 &&
                cached.Bones.TryGetValue(profile.Bodies[0].Bone, out var first) && SkeletonHierarchy.IsAlive(first)
                ? cached.Bones : _damage.BoneMap(e);
            if (!bones.TryGetValue(profile.Bodies[0].Bone, out var root) || !SkeletonHierarchy.IsAlive(root)) return;
            if (!_byBody.TryGetValue(e, out var shape))
                _byBody.Add(e, shape = new Shape { Body = e, RefreshAt = _clock + ((e.Id & 15) / 16.0) / 15.0 });
            shape.Frame = _frame;
            shape.Profile = profile;
            shape.Bones = bones;
            shape.Root = root.Get<TransformComponent>().WorldMatrix.GetTranslation();
            shape.Built = false;
            _shapes.Add(shape);
            var key = Cell(shape.Root);
            if (!_cells.TryGetValue(key, out var bucket))
                _cells[key] = bucket = _pool.TryPop(out var spare) ? spare : new List<Shape>();
            bucket.Add(shape);
        });
        return _shapes;
    }

    private List<(BoneColliderDefinition Collider, ColliderPose Pose, float Radius)> PartsOf(Shape shape)
    {
        if (shape.Built) return shape.Parts;
        shape.Built = true;
        shape.Low = new(float.MaxValue);
        shape.High = new(float.MinValue);
        shape.Parts.Clear();
        var bones = shape.Bones;
        foreach (var def in shape.Profile.Bodies)
            if (!LimbSystem.Gone(shape.Body, def.Bone) && bones.TryGetValue(def.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone))
            {
                var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
                float radius = Size(def);
                var center = (pose.Center - shape.Root).ToFloat();
                var extent = new Vector3(radius + 0.0001f);
                shape.Low = Vector3.Min(shape.Low, center - extent);
                shape.High = Vector3.Max(shape.High, center + extent);
                shape.Parts.Add((def, pose, radius));
            }
        return shape.Parts;
    }
}
