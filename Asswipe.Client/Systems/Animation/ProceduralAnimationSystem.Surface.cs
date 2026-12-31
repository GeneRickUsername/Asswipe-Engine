using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Ground-sticking foot placement: world-space stance pinning (prevents foot sliding while planted), exact ground-hit
/// vertical snapping (zero hover), wall pushback, slope ankle alignment, and pelvis drop on uneven ground.
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private sealed class FootState
    {
        public float Height;
        public Vector3 Push;
        public Quaternion Tilt = Quaternion.Identity;
        public bool Started;
        public bool Pinned;
        public Vector3D<double> PinnedWorld;
    }

    private sealed class RigSurface
    {
        public readonly Dictionary<string, FootState> Feet = new(StringComparer.Ordinal);
        public float Drop;
    }

    private readonly struct PlacedLimb
    {
        public readonly int Chain;
        public readonly bool Foot;
        public readonly string Bone;
        public readonly bool InStance;
        public readonly float LegLength;
        public readonly float RestFootY;
        public readonly float AnklePitch;

        public PlacedLimb(int chain, bool foot, string bone, bool inStance, float legLength, float restFootY, float anklePitch = 0f)
        {
            Chain = chain;
            Foot = foot;
            Bone = bone;
            InStance = inStance;
            LegLength = legLength;
            RestFootY = restFootY;
            AnklePitch = anklePitch;
        }
    }

    private readonly RigMap<RigSurface> _surfaces = new();
    private readonly List<PlacedLimb> _placed = new();

    private void ApplySurface(Entity rig, ref ProceduralLocomotionComponent loco, ref FabrikChainSourceComponent source,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest,
        Vector3D<double> rootPos, Quaternion rootRot, float dt)
    {
        var settings = loco.Surface;
        if (settings == null || !settings.Enabled || Core.WorldQuery == null) return;

        // Crawl handles its own elbow/knee/heel terrain sampling; skip standing foot surface rays while crawling.
        if (rig.Has<CombatMovementComponent>() && rig.Get<CombatMovementComponent>().CrawlWeight > 0.35f) return;

        if (!_surfaces.TryGetValue(rig, out var state))
            _surfaces[rig] = state = new RigSurface();

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rootRot);
        forward -= up * Vector3.Dot(forward, up);
        forward = FabrikSolver.TryNormalize(forward, out var f) ? f : Vector3.UnitZ;
        float groundCos = MathF.Cos(Math.Clamp(settings.GroundAngle, 0f, 89f) * MathF.PI / 180f);
        float ease = settings.Smoothing > 0f ? 1f - MathF.Exp(-settings.Smoothing * MathF.Max(0f, dt)) : 1f;
        bool grounded = !rig.Has<CombatMovementComponent>() || rig.Get<CombatMovementComponent>().Grounded;
        Vector3D<double> InWorld(Vector3 fromRoot) => rootPos + fromRoot.ToDouble();

        float lowest = 0f;
        foreach (var limb in _placed)
        {
            if (!limb.Foot) continue;
            var spec = source.Chains[limb.Chain];
            Vector3 desiredTarget = (spec.TargetPosition - rootPos).ToFloat();
            if (!state.Feet.TryGetValue(limb.Bone, out var foot)) state.Feet[limb.Bone] = foot = new FootState();

            // --- World-space stance pinning: while planted in stance, lock horizontal X/Z onto the exact ground point ---
            // When coming to a full stop, gently recenter pinned feet under the hip line so pelvis & legs never sit off-line.
            bool stopping = loco.MoveSpeed < 0.12f && loco.StrideAmount < 0.15f;
            Vector3 target = desiredTarget;
            if (grounded && limb.InStance)
            {
                if (!foot.Pinned)
                {
                    foot.Pinned = true;
                    foot.PinnedWorld = InWorld(desiredTarget);
                }
                else
                {
                    Vector3 pinnedRel = (foot.PinnedWorld - rootPos).ToFloat();
                    if (stopping)
                    {
                        float recenter = 1f - MathF.Exp(-8.5f * MathF.Max(0f, dt));
                        pinnedRel = Vector3.Lerp(pinnedRel, desiredTarget, recenter);
                        foot.PinnedWorld = InWorld(pinnedRel);
                    }
                    else
                    {
                        Vector3 delta = pinnedRel - desiredTarget;
                        Vector3 flatDelta = delta - up * Vector3.Dot(delta, up);
                        float maxDrift = MathF.Max(0.22f, limb.LegLength * 0.42f);
                        float dist = flatDelta.Length();
                        if (dist > maxDrift)
                        {
                            pinnedRel = desiredTarget + flatDelta * (maxDrift / dist);
                            foot.PinnedWorld = InWorld(pinnedRel);
                        }
                    }
                    float desiredY = Vector3.Dot(desiredTarget, up);
                    Vector3 pinnedFlat = pinnedRel - up * Vector3.Dot(pinnedRel, up);
                    target = pinnedFlat + up * desiredY;
                }
            }
            else
            {
                foot.Pinned = false;
            }

            // --- Ground under the foot: stick planted feet directly onto the terrain surface (zero hover!) ---
            float lift = Vector3.Dot(target, up); // includes RestFootY + swing arc height
            Vector3 onPlane = target - up * lift;
            float above = MathF.Max(0.05f, settings.MaxStepUp) + 0.12f;
            float ground = 0f;
            bool hitGround = false;
            Vector3 normal = up;
            if (grounded && Core.WorldQuery.RaycastWorld(InWorld(onPlane + up * above), -up, above + MathF.Max(0f, settings.MaxStepDown), out var g)
                && g.Distance > 1e-3f && Vector3.Dot(g.Normal, up) >= groundCos)
            {
                ground = above - g.Distance;
                normal = Vector3.Normalize(g.Normal);
                hitGround = true;
            }

            // While planted in stance, snap immediately to the ground surface so the sole never floats or lags through slopes;
            // lift the ankle joint slightly when rolling up onto the toes (toe-off push-off OR idle half-kneel rear foot)
            // so the ball of the foot/toes stays flush on the ground while the heel lifts naturally!
            float toeRollLift = limb.AnklePitch > 0.04f ? 0.082f * MathF.Sin(MathF.Min(limb.AnklePitch, 1.05f)) : 0f;
            if (hitGround && limb.InStance)
            {
                foot.Height = ground;
                target = onPlane + up * (ground + limb.RestFootY + toeRollLift);
                foot.PinnedWorld = InWorld(target);
            }
            else
            {
                foot.Height = foot.Started ? foot.Height + (ground - foot.Height) * ease : ground;
                target += up * foot.Height;
            }

            // --- Walls: push foot out of vertical obstacles ---
            Vector3 push = Vector3.Zero;
            Vector3 centre = up * (Vector3.Dot(target, up) + 0.06f);
            Vector3 outward = target + up * 0.06f - centre;
            float reach = outward.Length();
            if (reach > 1e-3f)
            {
                Vector3 dir = outward / reach;
                if (Core.WorldQuery.RaycastWorld(InWorld(centre), dir, reach + settings.WallClearance, out var w) && Vector3.Dot(w.Normal, up) < groundCos)
                {
                    float allowed = MathF.Max(0f, w.Distance - settings.WallClearance);
                    if (allowed < reach) push -= dir * (reach - allowed);
                }
            }
            float toe = MathF.Max(0f, settings.ToeLength);
            if (toe > 0f && Core.WorldQuery.RaycastWorld(InWorld(target + push + up * 0.05f), forward, toe + settings.WallClearance, out var t)
                && Vector3.Dot(t.Normal, up) < groundCos)
            {
                float allowed = MathF.Max(0f, t.Distance - settings.WallClearance);
                push -= forward * (toe - allowed);
            }
            foot.Push = foot.Started ? Vector3.Lerp(foot.Push, push, ease) : push;
            target += foot.Push;

            // --- Slope: align foot sole flush with ground normal ---
            Quaternion tiltWorld = Quaternion.Identity;
            float maxTilt = Math.Clamp(settings.MaxTilt, 0f, 89f) * MathF.PI / 180f;
            if (hitGround && maxTilt > 0f)
            {
                float angle = MathF.Acos(Math.Clamp(Vector3.Dot(up, normal), -1f, 1f));
                if (angle > 1e-3f && FabrikSolver.TryNormalize(Vector3.Cross(up, normal), out var axis))
                    tiltWorld = Quaternion.CreateFromAxisAngle(axis, MathF.Min(angle, maxTilt));
            }
            foot.Tilt = foot.Started ? Quaternion.Normalize(Quaternion.Slerp(foot.Tilt, tiltWorld, ease)) : tiltWorld;
            foot.Started = true;

            if (bones.TryGetValue(limb.Bone, out var footBone))
            {
                // Keep the foot sole flat on the floor (from rest-pose sole orientation + terrain slope tilt) whenever planted
                // in stance, rather than inheriting the bent shin's forward/back pitch during crouches and strides!
                if (hitGround && rest != null && PosedWorld(footBone, rest, out _, out Quaternion restFootWorldRot))
                {
                    Quaternion flatWorld = MathF.Abs(foot.Tilt.W) < 0.99999f
                        ? Quaternion.Normalize(Quaternion.Concatenate(restFootWorldRot, foot.Tilt))
                        : Quaternion.Normalize(restFootWorldRot);
                    if (MathF.Abs(limb.AnklePitch) > 0.01f)
                    {
                        // Preserve real heel-strike dorsiflexion, rear toe-off plantarflexion, and half-kneel rear toe-stand
                        // on top of the terrain-aligned flat sole instead of erasing stance ankle roll!
                        Vector3 charLeft = Vector3.Normalize(Vector3.Cross(up, forward));
                        Quaternion ankleRot = Quaternion.CreateFromAxisAngle(charLeft, limb.AnklePitch);
                        flatWorld = Quaternion.Normalize(Quaternion.Concatenate(flatWorld, ankleRot));
                    }
                    if (limb.InStance)
                    {
                        spec.HasTargetRotation = true;
                        spec.TargetRotation = flatWorld;
                    }
                    else if (PosedWorld(footBone, working, out _, out Quaternion swingFootWorldRot))
                    {
                        spec.HasTargetRotation = true;
                        spec.TargetRotation = Quaternion.Normalize(Quaternion.Slerp(flatWorld, swingFootWorldRot, 0.35f));
                    }
                }
                else if (hitGround && PosedWorld(footBone, working, out _, out Quaternion footWorldRot))
                {
                    spec.HasTargetRotation = true;
                    spec.TargetRotation = Quaternion.Normalize(footWorldRot);
                }
            }

            spec.TargetPosition = InWorld(target);
            source.Chains[limb.Chain] = spec;
            lowest = MathF.Min(lowest, foot.Height);

            var snap = DebugSnapshots.TryGetValue(rig, out var curSnap) ? curSnap : default;
            if (limb.Bone == "foot.L") { snap.LeftFootPinned = foot.Pinned; snap.LeftFootTargetWorld = spec.TargetPosition; snap.LeftKneePoleWorld = spec.PolePosition; }
            else if (limb.Bone == "foot.R") { snap.RightFootPinned = foot.Pinned; snap.RightFootTargetWorld = spec.TargetPosition; snap.RightKneePoleWorld = spec.PolePosition; }
            DebugSnapshots[rig] = snap;
        }

        float drop = settings.DropPelvis ? Math.Clamp(lowest, -MathF.Max(0f, settings.MaxPelvisDrop), 0f) : 0f;
        state.Drop += (drop - state.Drop) * ease;
        if (state.Drop < -1e-4f)
        {
            Entity rootBone = _grounding.RootBone(rig);
            if (SkeletonHierarchy.IsAlive(rootBone))
            {
                RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * state.Drop);
                Recommit(rootBone, working);
            }
        }
    }

    private static void Recommit(Entity bone, Dictionary<string, BonePoseSample> working)
    {
        if (!SkeletonHierarchy.IsAlive(bone) || !bone.Has<BoneComponent>() || !bone.Has<TransformComponent>()) return;
        if (!working.TryGetValue(bone.Get<BoneComponent>().BoneName ?? string.Empty, out var sample)) return;
        ref var tr = ref bone.Get<TransformComponent>();
        tr.Position = new Vector3D<double>(sample.Position.X, sample.Position.Y, sample.Position.Z);
        tr.Rotation = Quaternion.Normalize(sample.Rotation);
        var parentWorld = SkeletonHierarchy.TryGetParent(bone, out var parent) ? SkeletonHierarchy.ComputeWorldMatrix(parent) : Matrix4X4<double>.Identity;
        SkeletonHierarchy.PropagateWorldMatrices(bone, parentWorld);
    }
}
