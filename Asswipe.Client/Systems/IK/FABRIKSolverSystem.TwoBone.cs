using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Systems.IK;

/// <summary>
/// Three-joint chains (hip-knee-ankle, shoulder-elbow-wrist) are solved in closed form by
/// <see cref="FabrikSolver.SolveTwoBone"/>, and written back with a twist that puts the middle joint's hinge axis on the
/// solved bend-plane normal. That makes the pose a function of the target, pole and socket alone: nothing carries over
/// from the previous frame, so there is no drift to accumulate and no second solution to flip into.
/// </summary>
public sealed partial class FABRIKSolverSystem
{
    private const float DefaultMaxBendDegrees = 175f;
    private readonly List<FabrikSolver.Capsule> _capsules = new();
    private readonly Vector3[] _tbPositions = new Vector3[3];
    private readonly float[] _tbLengths = new float[2];

    /// <summary>Full-transform effector target in world space, or null when the chain targets position only.</summary>
    private static Quaternion? EffectorTargetRotation(in FabrikChainSpec spec)
    {
        if (!spec.HasTargetRotation || !FabrikSolver.IsFinite(spec.TargetRotation) || spec.TargetRotation.LengthSquared() < 1e-8f)
            return null;
        Quaternion target = Quaternion.Normalize(spec.TargetRotation);
        if (!spec.TargetIsSocket) return target;
        // socketWorld = socketLocal then effectorWorld  =>  effectorWorld = inverse(socketLocal) then socketWorld.
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(SocketRotation(in spec)), target));
    }

    private static Quaternion SocketRotation(in FabrikChainSpec spec) =>
        spec.EffectorSocketRotation.LengthSquared() > 1e-8f && FabrikSolver.IsFinite(spec.EffectorSocketRotation)
            ? Quaternion.Normalize(spec.EffectorSocketRotation)
            : Quaternion.Identity;

    private void SolveTwoBoneChain(Entity rigEntity, ref FabrikChainSpec spec, List<Entity> chain, Vector3D<double> origin,
        Vector3 target, Vector3 pole, Quaternion parentOfRootRotation, Entity rootParent, float totalLength, int watchIndex)
    {
        Quaternion rigRotation = ComputeWorldRotation(rigEntity);
        var settings = new FabrikSolver.TwoBoneSettings
        {
            Pole = pole,
            PoleFallback = spec.PoleFallback.LengthSquared() > FabrikSolver.EpsilonSq && FabrikSolver.IsFinite(spec.PoleFallback)
                ? Vector3.Transform(spec.PoleFallback, rigRotation)
                : Vector3.Zero,
            MinBend = 0f,
            MaxBend = DefaultMaxBendDegrees * MathF.PI / 180f,
            SoftReach = MathF.Max(0f, spec.SoftReach),
            LimbRadius = MathF.Max(0f, spec.LimbRadius),
        };

        // The middle joint's limit becomes a bend range. A fixed-plane hinge (no twist) also decides the bend plane and
        // side by itself: the joint flexes about its own hinge axis (carried by the pose above it), positive angles only,
        // so editing the axis, the range or the twist flag changes the solved pose. Chain-level bend axes and poles only
        // steer joints whose limit leaves the plane free (twisting hinges, cones, no limit).
        ref readonly var limit = ref _limits[1];
        Vector3 hingeLocal = Vector3.Zero;
        bool hingeDecidesPlane = false;
        switch (limit.Type)
        {
            case IKConstraintType.Hinge:
                settings.MinBend = MathF.Max(0f, limit.MinHingeRadians);
                settings.MaxBend = MathF.Max(settings.MinBend, MathF.Max(limit.MaxHingeRadians, -limit.MinHingeRadians));
                settings.HintNormal = limit.HingeAxis;
                if (TryGetConstraint(rigEntity, chain[1], out var c) && c.HingeAxis.LengthSquared() > 1e-10f)
                    hingeLocal = Vector3.Normalize(c.HingeAxis);
                else
                    hingeLocal = Vector3.UnitX;
                hingeDecidesPlane = !limit.AllowTwist && limit.HingeAxis.LengthSquared() > FabrikSolver.EpsilonSq;
                break;
            case IKConstraintType.Cone:
                settings.MaxBend = limit.MaxConeRadians;
                break;
        }

        if (hingeDecidesPlane)
            settings.Pole = Vector3.Zero;
        else if (spec.BendAxis.LengthSquared() > FabrikSolver.EpsilonSq && FabrikSolver.IsFinite(spec.BendAxis))
            settings.HintNormal = Vector3.Normalize(Vector3.Transform(spec.BendAxis, rigRotation));

        _capsules.Clear();
        if (spec.AvoidBody) CollectCapsules(rigEntity, origin, rigRotation);
        var avoid = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_capsules);

        Quaternion? effectorWorld = EffectorTargetRotation(in spec);
        if (!hingeDecidesPlane && effectorWorld.HasValue && spec.PoleFromEffectorWeight > 0f && spec.PoleFromEffector.LengthSquared() > FabrikSolver.EpsilonSq)
        {
            Vector3 fromHand = Vector3.Normalize(Vector3.Transform(spec.PoleFromEffector, effectorWorld.Value));
            float w = Math.Clamp(spec.PoleFromEffectorWeight, 0f, 1f);
            Vector3 basePole = FabrikSolver.TryNormalize(pole, out var bp) ? bp : fromHand;
            settings.Pole = Vector3.Lerp(basePole, fromHand, w);
        }

        Vector3 effectorDirLocal = EffectorAxisLocal(chain[2]);
        float cone = spec.EffectorConeDegrees > 0f ? spec.EffectorConeDegrees * MathF.PI / 180f : 0f;

        _tbLengths[0] = _lengths[0];
        _tbLengths[1] = _lengths[1];
        var result = FabrikSolver.Result.Skipped;
        Vector3 bendNormal = Vector3.UnitX;

        // A wrist limit changes the hand's rotation, which moves where the wrist must be for the socket to land: a few
        // passes settle both (each pass only ever swings the hand back toward the forearm).
        for (int pass = 0; pass < 3; pass++)
        {
            Vector3 wrist = target;
            if (effectorWorld.HasValue && spec.TargetIsSocket)
                wrist = target - Vector3.Transform(spec.EffectorSocketPosition, effectorWorld.Value);

            _tbPositions[0] = _positions[0];
            _tbPositions[1] = _positions[1];
            _tbPositions[2] = _positions[2];
            float turn = spec.AvoidTurn;
            result = FabrikSolver.SolveTwoBone(_tbPositions, _tbLengths, wrist, settings, avoid, spec.Tolerance, out bendNormal, ref turn);
            spec.AvoidTurn = turn;
            if (result == FabrikSolver.Result.Skipped) return;

            if (!effectorWorld.HasValue || cone <= 0f || effectorDirLocal == Vector3.Zero) break;
            if (!FabrikSolver.TryNormalize(_tbPositions[2] - _tbPositions[1], out var forearm)) break;
            Vector3 handDir = Vector3.Transform(effectorDirLocal, effectorWorld.Value);
            Vector3 limited = FabrikSolver.ConstrainCone(forearm, handDir, cone);
            if (Vector3.Dot(limited, handDir) > 1f - 1e-6f) break;
            effectorWorld = Quaternion.Normalize(Quaternion.Concatenate(effectorWorld.Value, FabrikSolver.FromToRotation(handDir, limited)));
        }

        _positions[1] = _tbPositions[1];
        _positions[2] = _tbPositions[2];

        WriteTwoBoneRotations(chain, parentOfRootRotation, hingeLocal, bendNormal, effectorWorld);

        if (watchIndex >= 0)
        {
            // The write twists the upper bone so the hinge lies on the bend normal: record the limit in that solved frame,
            // so the editor's arc and angle readout show the constraint the pose actually has.
            if (limit.Type != IKConstraintType.None && TryGetConstraint(rigEntity, chain[1], out var solvedConstraint))
                _limits[1] = FabrikJointLimit.From(solvedConstraint, ComputeWorldRotation(chain[1]));
            Record(watchIndex, chain, 3, origin, target, settings.Pole, totalLength, result);
        }

        Matrix4X4<double> rootParentWorld = SkeletonHierarchy.IsAlive(rootParent)
            ? SkeletonHierarchy.ComputeWorldMatrix(rootParent)
            : Matrix4X4<double>.Identity;
        SkeletonHierarchy.PropagateWorldMatrices(chain[0], rootParentWorld);
    }

    /// <summary>
    /// Swing each bone onto its solved direction, then twist it about that direction so the hinge axis lies on the bend
    /// normal. The upper bone gets the same axis carried through the middle joint's current local rotation, so the
    /// joint between them stays a pure hinge.
    /// </summary>
    private void WriteTwoBoneRotations(List<Entity> chain, Quaternion parentOfRootRotation, Vector3 hingeLocal, Vector3 bendNormal, Quaternion? effectorWorld)
    {
        Quaternion midLocalBefore = SafeNormalize(chain[1].Get<TransformComponent>().Rotation);
        Quaternion solvedParentWorld = parentOfRootRotation;

        for (int i = 0; i < 3; i++)
        {
            ref var transform = ref chain[i].Get<TransformComponent>();
            Quaternion newWorld;

            if (i < 2)
            {
                Vector3 oldDir = _initialPositions[i + 1] - _initialPositions[i];
                Vector3 newDir = _positions[i + 1] - _positions[i];
                newWorld = Quaternion.Concatenate(_worldRotations[i], FabrikSolver.FromToRotation(oldDir, newDir));

                if (hingeLocal != Vector3.Zero && FabrikSolver.TryNormalize(newDir, out var dir))
                {
                    Vector3 axisLocal = i == 1 ? hingeLocal : Vector3.Transform(hingeLocal, midLocalBefore);
                    Vector3 axis = Vector3.Transform(axisLocal, newWorld);
                    Vector3 have = axis - dir * Vector3.Dot(axis, dir);
                    Vector3 want = bendNormal - dir * Vector3.Dot(bendNormal, dir);
                    if (FabrikSolver.TryNormalize(have, out have) && FabrikSolver.TryNormalize(want, out want))
                    {
                        float twist = MathF.Atan2(Vector3.Dot(Vector3.Cross(have, want), dir), Math.Clamp(Vector3.Dot(have, want), -1f, 1f));
                        if (float.IsFinite(twist))
                            newWorld = Quaternion.Normalize(Quaternion.Concatenate(newWorld, Quaternion.CreateFromAxisAngle(dir, twist)));
                    }
                }
            }
            else if (effectorWorld.HasValue)
            {
                newWorld = effectorWorld.Value;
            }
            else
            {
                newWorld = Quaternion.Concatenate(SafeNormalize(transform.Rotation), solvedParentWorld);
            }

            Quaternion local = SafeNormalize(Quaternion.Concatenate(newWorld, Quaternion.Inverse(solvedParentWorld)));
            if (FabrikSolver.IsFinite(local))
                transform.Rotation = local;

            solvedParentWorld = Quaternion.Concatenate(SafeNormalize(transform.Rotation), solvedParentWorld);
        }
    }

    /// <summary>
    /// The effector's own direction in its local space: toward the average of its children (the palm and fingers from
    /// the hand, the toes from the foot). Local positions are never rewritten, so this is constant for a rig.
    /// </summary>
    private static Vector3 EffectorAxisLocal(Entity effector)
    {
        if (!effector.Has<ChildrenComponent>()) return Vector3.Zero;
        var children = effector.Get<ChildrenComponent>().Entities;
        if (children == null) return Vector3.Zero;
        Vector3 sum = Vector3.Zero;
        foreach (var child in children)
        {
            if (!SkeletonHierarchy.IsAlive(child) || !child.Has<TransformComponent>()) continue;
            sum += child.Get<TransformComponent>().Position.ToFloat();
        }
        return FabrikSolver.TryNormalize(sum, out var dir) ? dir : Vector3.Zero;
    }

    /// <summary>The rig's avoid capsules in this chain's solver space (world-aligned, relative to <paramref name="origin"/>).</summary>
    private void CollectCapsules(Entity rigEntity, Vector3D<double> origin, Quaternion rigRotation)
    {
        var list = rigEntity.Get<FabrikChainSourceComponent>().AvoidCapsules;
        if (list == null || list.Count == 0) return;

        var cache = GetRigCache(rigEntity);
        Vector3D<double> rigOrigin = SkeletonHierarchy.ComputeWorldMatrix(rigEntity).GetTranslation();

        foreach (var cap in list)
        {
            if (!(cap.Radius > 0f)) continue;
            if (!TryCapsulePoint(rigEntity, cache, cap.StartBone, cap.StartOffset, rigOrigin, origin, rigRotation, out var a) ||
                !TryCapsulePoint(rigEntity, cache, cap.EndBone, cap.EndOffset, rigOrigin, origin, rigRotation, out var b))
                continue;
            _capsules.Add(new FabrikSolver.Capsule { A = a, B = b, Radius = cap.Radius });
        }
    }

    private bool TryCapsulePoint(Entity rigEntity, RigCache cache, string bone, Vector3 offset, Vector3D<double> rigOrigin,
        Vector3D<double> origin, Quaternion rigRotation, out Vector3 point)
    {
        Vector3D<double> basePoint = rigOrigin;
        if (!string.IsNullOrWhiteSpace(bone))
        {
            if (!TryLookup(rigEntity, cache, bone, out Entity e)) { point = default; return false; }
            basePoint = SkeletonHierarchy.ComputeWorldMatrix(e).GetTranslation();
        }
        point = (basePoint - origin).ToFloat() + Vector3.Transform(offset, rigRotation);
        return FabrikSolver.IsFinite(point);
    }

    /// <summary>World-space avoid capsules of a rig, for overlays and editors.</summary>
    public int GetAvoidCapsules(Entity rigEntity, List<(Vector3D<double> A, Vector3D<double> B, float Radius)> into)
    {
        into.Clear();
        if (!SkeletonHierarchy.IsAlive(rigEntity) || !rigEntity.Has<FabrikChainSourceComponent>()) return 0;
        _capsules.Clear();
        Vector3D<double> origin = SkeletonHierarchy.ComputeWorldMatrix(rigEntity).GetTranslation();
        CollectCapsules(rigEntity, origin, ComputeWorldRotation(rigEntity));
        foreach (var c in _capsules) into.Add((origin + c.A.ToDouble(), origin + c.B.ToDouble(), c.Radius));
        _capsules.Clear();
        return into.Count;
    }
}
