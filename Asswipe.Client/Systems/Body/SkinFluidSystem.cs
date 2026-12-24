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

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 49;

    /// <summary>A body as it is in this frame. Its hit shapes are only put in their places when something is near it.</summary>
    private sealed class Shape
    {
        public Entity Body;
        public RagdollProfilePrototype Profile = null!;
        public Vector3D<double> Root;
        public List<(BoneColliderDefinition Collider, ColliderPose Pose)>? Parts;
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
        Touches = 0;
        if (!Enabled) return;
        Land();
        foreach (var body in _skin.WetBodies) Touch(body);
    }

    // ------------------------------------------------------------------ falling drops

    /// <summary>Takes a drop that went from one point to another if skin was in its way. The body it came from is not in its way at first.</summary>
    public bool Catch(Vector3D<double> from, Vector3D<double> to, Vector3D<double> start, Entity source, string fluid, float litres)
    {
        if (!Enabled || !_skin.BloodFlow || !(litres > 0f)) return false;
        Vector3 way = (to - from).ToFloat();
        float length = way.Length();
        if (length < 1e-6f) return false;
        way /= length;
        bool near = source != Entity.Null && (from - start).LengthSquared < Rules.LeaveDistance * Rules.LeaveDistance;

        float best = length;
        Entity body = Entity.Null;
        Vector3D<double> at = default;
        foreach (var shape in Shapes())
        {
            float reach = Rules.BodyReach + length;
            if (near && shape.Body == source || (shape.Root - from).LengthSquared > reach * reach) continue;
            foreach (var (collider, pose) in PartsOf(shape))
            {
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
        int count = Math.Min(_landings.Count, Rules.LandingsPerFrame);
        for (int i = 0; i < count; i++)
        {
            var drop = _landings[i];
            if (_skin.TryFindSkin(drop.Body, drop.At, out var at) && _skin.AddFluid(drop.Body, at, drop.Fluid, drop.Litres)) continue;
            // The body is gone from there: the drop falls on.
            _particles.Drip(drop.At, drop.Fluid, drop.Litres, drop.Body);
            LitresLanded -= drop.Litres;
        }
        _landings.RemoveRange(0, count);
    }

    // ------------------------------------------------------------------ bodies that touch

    private void Touch(Entity body)
    {
        var mine = Shapes().Find(s => s.Body == body);
        if (mine == null) return;
        _contacts.Clear();
        foreach (var other in Shapes())
        {
            if (other == mine || (other.Root - mine.Root).LengthSquared > 4f * Rules.BodyReach * Rules.BodyReach || !_skin.IsPaintable(other.Body)) continue;
            _places.Clear();
            foreach (var (a, poseA) in PartsOf(mine))
                foreach (var (b, poseB) in PartsOf(other))
                {
                    float far = Size(a) + Size(b) + Rules.TouchGap;
                    if ((poseA.Center - poseB.Center).LengthSquared <= far * far) ColliderTouch.Collect(a, poseA, b, poseB, Rules.TouchGap, Rules.TouchReach, _places);
                }
            foreach (var (at, gap) in _places) _contacts.Add(new BloodFlowPass.Contact(at, Rules.TouchReach, gap, other.Body));
        }
        if (_contacts.Count == 0) return;
        _contacts.Sort((a, b) => a.Gap.CompareTo(b.Gap));
        Touches += _contacts.Count;
        _skin.SetContacts(body, _contacts);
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
        Core.World.Query(in Bodies, (Entity e) =>
        {
            if (_damage.ProfileOf(e) is { Bodies.Count: > 0 } profile) _shapes.Add(new Shape { Body = e, Profile = profile });
        });
        for (int i = _shapes.Count - 1; i >= 0; i--)
        {
            var shape = _shapes[i];
            if (_damage.BoneMap(shape.Body).TryGetValue(shape.Profile.Bodies[0].Bone, out var root) && SkeletonHierarchy.IsAlive(root)) shape.Root = root.Get<TransformComponent>().WorldMatrix.GetTranslation();
            else _shapes.RemoveAt(i);
        }
        return _shapes;
    }

    private List<(BoneColliderDefinition Collider, ColliderPose Pose)> PartsOf(Shape shape)
    {
        if (shape.Parts != null) return shape.Parts;
        shape.Parts = new();
        var bones = _damage.BoneMap(shape.Body);
        foreach (var def in shape.Profile.Bodies)
            if (!LimbSystem.Gone(shape.Body, def.Bone) && bones.TryGetValue(def.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone))
                shape.Parts.Add((def, BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def)));
        return shape.Parts;
    }
}
