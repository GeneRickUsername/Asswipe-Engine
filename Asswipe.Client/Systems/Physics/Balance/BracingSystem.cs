using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems.Physics;

/// <summary>
/// The body's own resistance to a push (Physics / -17, before the balance systems), in two kinds, split by direction:
/// <list type="bullet">
/// <item><b>Bracing</b> acts on the part of the CoM's motion that runs down a grounded thigh (the leg is pushed along its
/// length, from its hip toward its foot): the leg pushes back, at <see cref="BraceNewtons"/> × Strength / 1001 per grounded
/// leg, which is the most it can act against. A leg that is off the floor, or a motion pulling along the thigh, gets none.</item>
/// <item><b>Muscular damping</b> acts on everything else (the perpendicular and rotational share, which bracing cannot touch):
/// <see cref="DampNewtons"/> × Strength / 1001 against the CoM's motion across the thighs.</item>
/// </list>
/// Both act only while the CoM is inside the <b>support prism</b>: the footprint of the grounded feet, extruded along the
/// opposite of the net force on the body (gravity alone: straight up; a push tilts it away from the push). Once the CoM is
/// pushed out of it neither acts, the full push moves the body, and CapturePointStepSystem takes the feet under it.
/// A force is applied as a change of the whole body's velocity over the step (force × time / mass), so it acts over time.
/// </summary>
public sealed class BracingSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -17;

    /// <summary>Force (N) each grounded leg can push back along its length at baseline Strength, and the muscles' damping
    /// force (N) across it. Starting values to tune.</summary>
    public float BraceNewtons { get; set; } = 100f;
    public float DampNewtons { get; set; } = 20f;
    /// <summary>The CoM may be this far outside the footprint (m) and still count as inside (the ankles handle that much).</summary>
    public float SupportMargin { get; set; } = 0.06f;
    /// <summary>Half the width of a sole (m): the footprint is this wide around the feet.</summary>
    public float FootRadius { get; set; } = 0.12f;
    /// <summary>Seconds over which the CoM's acceleration (what tilts the prism) is smoothed.</summary>
    public float AccelSmoothing { get; set; } = 0.1f;

    private static readonly string[] Bodies =
    {
        "hips", "spine", "chest", "neck", "head", "thigh.L", "thigh.R", "shin.L", "shin.R", "foot.L", "foot.R",
        "upper_arm.L", "upper_arm.R", "forearm.L", "forearm.R", "hand.L", "hand.R"
    };

    private readonly QueryDescription _query = new QueryDescription().WithAll<ActiveRagdollRigComponent, BalanceMetricsComponent, RagdollComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        float dt = _bepu.PeekStepTime(deltaTime);
        if (dt <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in _query, (Entity e, ref ActiveRagdollRigComponent rig, ref RagdollComponent ragdoll) =>
        {
            if (rig.Balancing && rig.Bound && ragdoll.Mode == RagdollMode.Active) _scratch.Add(e);
        });
        foreach (var e in _scratch) Step(e, dt);
    }

    private void Step(Entity e, float dt)
    {
        ref var m = ref e.Get<BalanceMetricsComponent>();
        m.CountFrom(_bepu.OriginFor(e.Get<TransformComponent>().Position));
        ref var rig = ref e.Get<ActiveRagdollRigComponent>();
        if (!_ragdolls.TryGetCenterOfMass(e, out var com, out var vel, out float mass) || mass <= 1f) return;
        Vector3 gravity = _bepu.GravityAt(_bepu.Out(com));
        float g = gravity.Length();
        Vector3 up = g > 1e-3f ? -gravity / g : Vector3.UnitY;
        if (g < 1e-3f) g = 9.81f;

        // The CoM's horizontal acceleration, smoothed: the push the body is feeling now.
        Vector3 across = vel - up * Vector3.Dot(vel, up);
        Vector3 prev = m.PrevCoMVelocity;
        Vector3 accel = m.Time > 0f ? (across - prev) / dt : Vector3.Zero;
        m.PrevCoMVelocity = across;
        float k = Math.Clamp(dt / MathF.Max(dt, AccelSmoothing), 0f, 1f);
        m.CoMAcceleration += (accel - m.CoMAcceleration) * k;

        // The support prism: the footprint of the grounded feet, extruded along -(net force) = up - acceleration / g.
        Vector3 axis = up - m.CoMAcceleration / g;
        if (Vector3.Dot(axis, up) < 0.2f) axis = Vector3.Normalize(up * 0.2f + Vector3.Normalize(axis - up * Vector3.Dot(axis, up)) * 0.98f);
        axis = Vector3.Normalize(axis);
        m.SupportAxis = axis;

        bool downL = m.Left.Contact && m.ActiveSwingFoot != SwingFoot.Left;
        bool downR = m.Right.Contact && m.ActiveSwingFoot != SwingFoot.Right;
        float ground = m.GroundHeight;
        Vector3 Flat(Vector3 p) => p - up * (Vector3.Dot(p, up) - ground);
        if (!downL && !downR)
        {
            m.InSupport = false; m.SupportOutside = float.PositiveInfinity;
            return;
        }
        Vector3 a = downL ? m.Left.Planted : m.Right.Planted;
        Vector3 b = downR ? m.Right.Planted : a;
        if (downL && !downR) b = a;
        // Where the CoM falls on the floor along the axis.
        float height = MathF.Max(0.1f, Vector3.Dot(com, up) - ground);
        Vector3 fall = com - axis * (height / MathF.Max(0.2f, Vector3.Dot(axis, up)));
        Vector3 projected = Flat(fall);
        m.SupportProjection = projected;
        Vector3 nearest = RagdollSystem.ClampToCapsule(projected, a, b, FootRadius);
        m.SupportOutside = Vector3.Distance(projected, nearest);
        m.InSupport = m.SupportOutside <= SupportMargin;
        if (!m.InSupport) return;

        // ---- bracing along each grounded thigh, then muscular damping on what is left across them
        // Tired legs (little oxygen in the blood) brace less, so a winded body is easier to push over.
        float strength = AttributesComponent.StrengthLinearOf(e) * (e.Has<LimbConditionComponent>() ? e.Get<LimbConditionComponent>().Availability : 1f);
        float perStep = dt / mass;
        Vector3 dv = Vector3.Zero;
        Vector3 v = vel;
        float braced = 0f;
        foreach (var (down, hip, ankle) in new[] { (downL, ActiveRagdollJoint.HipL, ActiveRagdollJoint.AnkleL), (downR, ActiveRagdollJoint.HipR, ActiveRagdollJoint.AnkleR) })
        {
            if (!down || !rig.TryBody(hip, out var hipBody) || !rig.TryBody(ankle, out var footBody) || !_bepu.BodyExists(hipBody) || !_bepu.BodyExists(footBody)) continue;
            Vector3 leg = _bepu.GetLocalPose(footBody).Position - _bepu.GetLocalPose(hipBody).Position; // hip toward foot
            if (leg.LengthSquared() < 1e-6f) continue;
            Vector3 along = Vector3.Normalize(leg);
            float pushed = Vector3.Dot(v, along); // motion down the thigh: the leg is compressed
            if (pushed <= 0f) continue;
            float take = MathF.Min(pushed, BraceNewtons * strength * perStep);
            dv -= along * take;
            v -= along * take;
            braced += take;
        }
        // Across the thighs: what is left that no leg can act against (the average leg direction is the axis).
        Vector3 legAxis = up;
        Vector3 rest = v - legAxis * Vector3.Dot(v, legAxis);
        float restSpeed = rest.Length();
        float damped = 0f;
        if (restSpeed > 1e-4f)
        {
            damped = MathF.Min(restSpeed, DampNewtons * strength * perStep);
            dv -= rest / restSpeed * damped;
        }
        m.BracedSpeed = braced; m.DampedSpeed = damped;
        if (dv.LengthSquared() < 1e-10f) return;
        foreach (var bone in Bodies) _ragdolls.AddBodyVelocity(e, bone, dv, Vector3.Zero);
    }
}
