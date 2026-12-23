using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.IK;

/// <summary>
/// Foot placement against the world (<see cref="FootSurfaceSettings"/>): after the stride cycle has placed each foot
/// target, the ground under it, the walls around it and the slope it stands on adjust it, and the hips drop when a foot
/// has to reach down. Only ray casts through <see cref="Core.WorldQuery"/>; nothing here moves the character itself.
/// </summary>
public sealed partial class ProceduralLocomotionSystem
{
    private sealed class FootState
    {
        public float Height;
        public Vector3 Push;
        public Quaternion Tilt = Quaternion.Identity;
        public bool Started;
    }

    private sealed class RigSurface
    {
        public readonly Dictionary<string, FootState> Feet = new(StringComparer.Ordinal);
        public float Drop;
        public bool DropApplied;
    }

    /// <summary>What the surface pass did to one foot last frame (tests, debug overlays).</summary>
    public readonly record struct FootSurfaceInfo(float Ground, bool GroundHit, float WallPush, float TiltDegrees, float PelvisDrop, Vector3D<double> Target);

    private readonly RigMap<RigSurface> _surfaces = new();

    /// <summary>Last frame's surface result per foot bone of each rig (tests, debug).</summary>
    public readonly RigMap<(Entity Rig, string Foot), FootSurfaceInfo> LastSurface = new(k => k.Rig);

    private readonly struct PlacedLimb
    {
        public readonly int Chain;
        public readonly bool Foot;
        public readonly string Bone;
        public PlacedLimb(int chain, bool foot, string bone) { Chain = chain; Foot = foot; Bone = bone; }
    }

    private readonly List<PlacedLimb> _placed = new();

    /// <summary>Ground, walls, slope and pelvis for the foot targets just placed (see the class summary).</summary>
    private void ApplySurface(Entity rig, ref ProceduralLocomotionComponent loco, ref FabrikChainSourceComponent source,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working, Vector3D<double> rootPos, Quaternion rootRot, float dt)
    {
        var settings = loco.Surface;
        if (settings == null || !settings.Enabled || Core.WorldQuery == null) return;

        if (!_surfaces.TryGetValue(rig, out var state))
        {
            _surfaces[rig] = state = new RigSurface();
        }

        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, rootRot));
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rootRot);
        forward -= up * Vector3.Dot(forward, up);
        forward = FabrikSolver.TryNormalize(forward, out var f) ? f : Vector3.UnitZ;
        float groundCos = MathF.Cos(Math.Clamp(settings.GroundAngle, 0f, 89f) * MathF.PI / 180f);
        float ease = settings.Smoothing > 0f ? 1f - MathF.Exp(-settings.Smoothing * MathF.Max(0f, dt)) : 1f;
        // In the air (jumping, falling) the feet are the pose's, not the ground's.
        bool grounded = !rig.Has<CombatMovementComponent>() || rig.Get<CombatMovementComponent>().Grounded;
        // Measured from the root: far from the middle of the world floats are too coarse for where the feet are in it.
        Vector3D<double> InWorld(Vector3 fromRoot) => rootPos + fromRoot.ToDouble();

        float lowest = 0f;
        foreach (var limb in _placed)
        {
            if (!limb.Foot) continue;
            var spec = source.Chains[limb.Chain];
            Vector3 target = (spec.TargetPosition - rootPos).ToFloat();
            if (!state.Feet.TryGetValue(limb.Bone, out var foot)) state.Feet[limb.Bone] = foot = new FootState();

            // --- Ground under the foot, relative to the plane the body stands on ---
            float lift = Vector3.Dot(target, up);              // stride lift above the body's plane
            Vector3 onPlane = target - up * lift;
            float above = MathF.Max(0.05f, settings.MaxStepUp) + 0.05f;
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
            foot.Height = foot.Started ? foot.Height + (ground - foot.Height) * ease : ground;
            target += up * foot.Height;

            // --- Walls: from the body's centre line out to the foot, then along the toes ---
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

            // --- Slope: tilt the foot toward the ground's normal ---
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

            if (bones.TryGetValue(limb.Bone, out var footBone) && MathF.Abs(foot.Tilt.W) < 0.99999f)
            {
                // World tilt -> character space: R^-1 * tilt * R.
                Quaternion tiltChar = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(rootRot, foot.Tilt), Quaternion.Inverse(rootRot)));
                RigPoseMath.RotateBoneInCharSpace(rig, footBone, working, tiltChar);
                Recommit(footBone, working);
            }

            spec.TargetPosition = InWorld(target);
            source.Chains[limb.Chain] = spec;
            lowest = MathF.Min(lowest, foot.Height);
            float tiltDeg = 2f * MathF.Acos(Math.Clamp(MathF.Abs(foot.Tilt.W), 0f, 1f)) * 180f / MathF.PI;
            LastSurface[(rig, limb.Bone)] = new FootSurfaceInfo(ground, hitGround, foot.Push.Length(), tiltDeg, state.Drop, spec.TargetPosition);
        }

        // --- Pelvis: drop the hips by the lower foot's step down, so that leg still reaches its ground ---
        float drop = settings.DropPelvis ? Math.Clamp(lowest, -MathF.Max(0f, settings.MaxPelvisDrop), 0f) : 0f;
        state.Drop += (drop - state.Drop) * ease;
        if (state.Drop < -1e-4f)
        {
            Entity rootBone = rig.Has<SkeletonComponent>() ? rig.Get<SkeletonComponent>().RootBone : Entity.Null;
            if (!SkeletonHierarchy.IsAlive(rootBone) || !rootBone.Has<BoneComponent>() || !working.ContainsKey(rootBone.Get<BoneComponent>().BoneName ?? string.Empty))
                bones.TryGetValue("hips", out rootBone);
            if (SkeletonHierarchy.IsAlive(rootBone))
            {
                RigPoseMath.TransformRoot(rig, rootBone, working, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * state.Drop);
                Recommit(rootBone, working);
            }
            state.DropApplied = SkeletonHierarchy.IsAlive(rootBone);
            // Hands swing relative to the body: they go down with it.
            foreach (var limb in _placed)
            {
                if (limb.Foot) continue;
                var spec = source.Chains[limb.Chain];
                spec.TargetPosition += (up * state.Drop).ToDouble();
                source.Chains[limb.Chain] = spec;
            }
        }
    }

    /// <summary>
    /// The pose was committed to the bones before the IK-target stage: write a bone's changed working sample to its
    /// transform and refresh the world matrices below it, so the solver (and everything after) sees it this frame.
    /// </summary>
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
