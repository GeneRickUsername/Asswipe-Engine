using System;
using System.Collections.Generic;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems.IK;

public sealed partial class FABRIKSolverSystem : EntitySystem
{
    private const float Epsilon = 1e-6f;
    private const float EpsilonSq = 1e-10f;

    private readonly QueryDescription _sourceQueryDesc = new QueryDescription()
        .WithAll<FabrikChainSourceComponent, TransformComponent>();

    // Per-rig bone name -> Entity cache to avoid re-scanning SkeletonComponent
    private readonly Dictionary<int, Dictionary<string, Entity>> _rigBoneCaches = new();
    private readonly List<Entity> _tempChain = new(16);

    private Vector3[] _positions = new Vector3[16];
    private float[] _lengths = new float[15];
    private Matrix4X4<double>[] _solvedWorldMatrices = new Matrix4X4<double>[16];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _sourceQueryDesc, (Entity rigEntity, ref FabrikChainSourceComponent source, ref TransformComponent _) =>
        {
            if (source.Chains == null || source.Chains.Count == 0)
                return;

            for (int i = source.Chains.Count - 1; i >= 0; i--)
            {
                var spec = source.Chains[i];

                if (!TryEnsureResolvedChain(rigEntity, ref spec))
                {
                    LogError($"[FABRIKSolverSystem] Removing invalid IK chain ('{spec.SourceBone}' -> '{spec.EndEffectorBone}') on entity #{rigEntity.Id}.");
                    source.Chains.RemoveAt(i);
                    continue;
                }

                SolveChain(ref spec);
                source.Chains[i] = spec;
            }
        });
    }

    private bool TryEnsureResolvedChain(Entity rigEntity, ref FabrikChainSpec spec)
    {
        spec.ResolvedEntities ??= new List<Entity>(Math.Max(2, spec.ChainLength > 0 ? spec.ChainLength + 1 : 8));

        if (spec.IsResolved && IsChainAlive(spec.ResolvedEntities))
            return true;

        if (string.IsNullOrWhiteSpace(spec.EndEffectorBone))
            return false;

        if (!_rigBoneCaches.TryGetValue(rigEntity.Id, out var boneMap))
        {
            boneMap = BuildRigBoneCache(rigEntity);
            if (boneMap == null)
                return false;

            _rigBoneCaches[rigEntity.Id] = boneMap;
        }

        if (!boneMap.TryGetValue(spec.EndEffectorBone, out Entity effectorBone) ||
            effectorBone == Entity.Null ||
            !effectorBone.IsAlive() ||
            !effectorBone.Has<TransformComponent>())
        {
            return false;
        }

        Entity sourceBone = Entity.Null;
        bool hasSourceBone = !string.IsNullOrWhiteSpace(spec.SourceBone);
        if (hasSourceBone)
        {
            if (!boneMap.TryGetValue(spec.SourceBone, out sourceBone) ||
                sourceBone == Entity.Null ||
                !sourceBone.IsAlive() ||
                !sourceBone.Has<TransformComponent>())
            {
                return false;
            }
        }

        _tempChain.Clear();
        Entity current = effectorBone;
        int maxSteps = spec.ChainLength > 0 ? spec.ChainLength : 16;

        for (int i = 0; i <= maxSteps; i++)
        {
            if (current == Entity.Null || !current.IsAlive() || !current.Has<TransformComponent>())
                break;

            _tempChain.Add(current);

            if (hasSourceBone && current == sourceBone)
                break;

            if (!current.Has<ParentComponent>())
                break;

            Entity parent = current.Get<ParentComponent>().Parent;
            if (parent == Entity.Null || parent == current || _tempChain.Contains(parent))
                break;

            current = parent;
        }

        if (hasSourceBone && (_tempChain.Count == 0 || _tempChain[^1] != sourceBone))
            return false;

        if (_tempChain.Count < 2)
            return false;

        _tempChain.Reverse(); // Source/Root (0) -> End-Effector (N-1)
        spec.ResolvedEntities.Clear();
        spec.ResolvedEntities.AddRange(_tempChain);
        spec.IsResolved = true;
        return true;
    }

    private static Dictionary<string, Entity>? BuildRigBoneCache(Entity rigEntity)
    {
        if (!rigEntity.IsAlive() || !rigEntity.Has<SkeletonComponent>())
            return null;

        var skeleton = rigEntity.Get<SkeletonComponent>();
        if (skeleton.BoneEntities == null || skeleton.BoneEntities.Length == 0)
            return null;

        var map = new Dictionary<string, Entity>(skeleton.BoneEntities.Length, StringComparer.Ordinal);
        foreach (var bone in skeleton.BoneEntities)
        {
            if (bone == Entity.Null || !bone.IsAlive() || !bone.Has<BoneComponent>() || !bone.Has<TransformComponent>())
                continue;

            string name = bone.Get<BoneComponent>().BoneName;
            if (!string.IsNullOrEmpty(name))
                map[name] = bone;
        }

        return map.Count > 0 ? map : null;
    }

    private static bool IsChainAlive(List<Entity> chain)
    {
        if (chain.Count < 2)
            return false;

        for (int i = 0; i < chain.Count; i++)
        {
            Entity e = chain[i];
            if (e == Entity.Null || !e.IsAlive() || !e.Has<TransformComponent>())
                return false;
        }

        return true;
    }

    private void SolveChain(ref FabrikChainSpec spec)
    {
        var chain = spec.ResolvedEntities;
        int boneCount = chain.Count;
        EnsureCapacity(boneCount);

        float totalLength = 0f;
        for (int i = 0; i < boneCount; i++)
        {
            var worldMat = chain[i].Get<TransformComponent>().WorldMatrix;
            if (!IsFinite(worldMat))
                return;

            _positions[i] = worldMat.GetTranslation().ToFloat();
            if (!IsFinite(_positions[i]))
                return;

            if (i > 0)
            {
                float d = Vector3.Distance(_positions[i - 1], _positions[i]);
                _lengths[i - 1] = d;
                totalLength += d;
            }
        }

        if (totalLength <= Epsilon)
            return;

        Vector3 target = spec.TargetPosition.ToFloat();
        Vector3 rootInitial = _positions[0];
        if (!IsFinite(target) || !IsFinite(rootInitial))
            return;

        float dist = Vector3.Distance(rootInitial, target);
        int iterations = spec.Iterations > 0 ? spec.Iterations : 10;
        float tol = spec.Tolerance > 0f ? spec.Tolerance : 0.001f;

        // Unreachable case (Algorithm 1, lines 1.4-1.12)
        if (dist >= totalLength)
        {
            for (int i = 0; i < boneCount - 1; i++)
            {
                float r = Vector3.Distance(target, _positions[i]);
                if (r > Epsilon)
                {
                    float k = _lengths[i] / r;
                    _positions[i + 1] = (1f - k) * _positions[i] + k * target;
                }
            }
        }
        else
        {
            // Reachable case (Algorithm 1, lines 1.15-1.40)
            for (int iter = 0; iter < iterations; iter++)
            {
                float difA = Vector3.Distance(_positions[boneCount - 1], target);
                if (difA <= tol)
                    break;

                // Stage 1: Backward / End-Effector -> Root
                _positions[boneCount - 1] = target;
                for (int i = boneCount - 2; i >= 0; i--)
                {
                    float r = Vector3.Distance(_positions[i + 1], _positions[i]);
                    if (r > Epsilon)
                    {
                        float k = _lengths[i] / r;
                        _positions[i] = (1f - k) * _positions[i + 1] + k * _positions[i];
                    }

                    ApplyJointConstraint(chain, _positions, i);
                }

                // Stage 2: Forward / Root -> End-Effector
                _positions[0] = rootInitial;
                for (int i = 0; i < boneCount - 1; i++)
                {
                    float r = Vector3.Distance(_positions[i + 1], _positions[i]);
                    if (r > Epsilon)
                    {
                        float k = _lengths[i] / r;
                        _positions[i + 1] = (1f - k) * _positions[i] + k * _positions[i + 1];
                    }

                    ApplyJointConstraint(chain, _positions, i);
                }
            }
        }

        ApplySolvedTransforms(chain, _positions, boneCount);
    }

    private static void ApplyJointConstraint(List<Entity> chain, Vector3[] positions, int index)
    {
        if (index <= 0 || index >= chain.Count - 1)
            return;

        Entity entity = chain[index];
        if (!entity.IsAlive() || !entity.Has<IKJointConstraintComponent>())
            return;

        ref readonly var constraint = ref entity.Get<IKJointConstraintComponent>();
        if (constraint.Type == IKConstraintType.None)
            return;

        Vector3 parentVec = positions[index] - positions[index - 1];
        Vector3 childVec = positions[index + 1] - positions[index];

        float parentLenSq = parentVec.LengthSquared();
        float childLenSq = childVec.LengthSquared();
        if (parentLenSq <= EpsilonSq || childLenSq <= EpsilonSq)
            return;

        float segLength = MathF.Sqrt(childLenSq);
        Vector3 parentDir = parentVec / MathF.Sqrt(parentLenSq);
        Vector3 currentDir = childVec / segLength;

        if (constraint.Type == IKConstraintType.Cone)
        {
            float maxRad = MathF.Max(0f, constraint.MaxAngleDegrees) * (MathF.PI / 180f);
            float dot = Math.Clamp(Vector3.Dot(parentDir, currentDir), -1f, 1f);
            float angle = MathF.Acos(dot);

            if (angle > maxRad)
            {
                Vector3 axis = Vector3.Cross(parentDir, currentDir);
                if (axis.LengthSquared() <= EpsilonSq)
                    return;

                Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), maxRad);
                Vector3 clampedDir = Vector3.Transform(parentDir, rot);
                if (IsFinite(clampedDir))
                    positions[index + 1] = positions[index] + clampedDir * segLength;
            }
        }
        else if (constraint.Type == IKConstraintType.Hinge)
        {
            Vector3 hingeAxis = constraint.HingeAxis.LengthSquared() > EpsilonSq
                ? Vector3.Normalize(constraint.HingeAxis)
                : Vector3.UnitX;

            Vector3 refDir = parentDir - hingeAxis * Vector3.Dot(parentDir, hingeAxis);
            Vector3 childProj = currentDir - hingeAxis * Vector3.Dot(currentDir, hingeAxis);

            if (refDir.LengthSquared() <= EpsilonSq || childProj.LengthSquared() <= EpsilonSq)
                return;

            refDir = Vector3.Normalize(refDir);
            childProj = Vector3.Normalize(childProj);

            float cosAngle = Math.Clamp(Vector3.Dot(refDir, childProj), -1f, 1f);
            float sign = Math.Sign(Vector3.Dot(Vector3.Cross(refDir, childProj), hingeAxis));
            float signedDeg = MathF.Acos(cosAngle) * sign * (180f / MathF.PI);

            float maxDeg = constraint.MaxHingeAngleDegrees != 0f
                ? constraint.MaxHingeAngleDegrees
                : constraint.MaxAngleDegrees;
            float minDeg = constraint.MinAngleDegrees;
            if (minDeg > maxDeg)
                (minDeg, maxDeg) = (maxDeg, minDeg);

            float clampedDeg = Math.Clamp(signedDeg, minDeg, maxDeg);
            if (MathF.Abs(clampedDeg - signedDeg) > 1e-4f)
            {
                Quaternion rot = Quaternion.CreateFromAxisAngle(hingeAxis, clampedDeg * (MathF.PI / 180f));
                Vector3 clampedDir = Vector3.Transform(refDir, rot);
                if (IsFinite(clampedDir))
                    positions[index + 1] = positions[index] + clampedDir * segLength;
            }
        }
    }

    private void ApplySolvedTransforms(List<Entity> chain, Vector3[] worldPositions, int boneCount)
    {
        for (int i = 0; i < boneCount; i++)
        {
            Entity entity = chain[i];
            if (entity == Entity.Null || !entity.IsAlive() || !entity.Has<TransformComponent>())
                continue;

            ref var transform = ref entity.Get<TransformComponent>();
            Vector3D<double> posD = worldPositions[i].ToDouble();
            if (!IsFinite(posD) || !IsFinite(transform.Scale))
                continue;

            if (i == 0)
            {
                if (entity.TryGet<ParentComponent>(out var p) &&
                    p.Parent != Entity.Null &&
                    p.Parent.IsAlive() &&
                    p.Parent.Has<TransformComponent>())
                {
                    var parentWorld = p.Parent.Get<TransformComponent>().WorldMatrix;
                    if (IsFinite(parentWorld) && Matrix4X4.Invert(parentWorld, out var invParent))
                    {
                        var localPos = Vector3D.Transform(posD, invParent);
                        if (IsFinite(localPos))
                            transform.Position = localPos;
                    }
                    else
                    {
                        transform.Position = posD;
                    }
                }
                else
                {
                    transform.Position = posD;
                }
            }
            else
            {
                Entity parentBone = chain[i - 1];
                if (parentBone.IsAlive() && parentBone.Has<TransformComponent>())
                {
                    var parentWorld = parentBone.Get<TransformComponent>().WorldMatrix;
                    if (IsFinite(parentWorld) && Matrix4X4.Invert(parentWorld, out var invParent))
                    {
                        var localPos = Vector3D.Transform(posD, invParent);
                        if (IsFinite(localPos))
                            transform.Position = localPos;
                    }
                    else
                    {
                        transform.Position = posD;
                    }
                }

                if (i < boneCount - 1)
                {
                    Vector3 toChildWorld = worldPositions[i + 1] - worldPositions[i];
                    if (toChildWorld.LengthSquared() > EpsilonSq)
                    {
                        Quaternion aimRot = SafeFromToRotation(Vector3.UnitZ, toChildWorld);
                        if (IsFinite(aimRot))
                            transform.Rotation = aimRot;
                    }
                }
            }

            if (!entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
        }
    }

    private static Quaternion SafeFromToRotation(Vector3 fromDir, Vector3 toDir)
    {
        float fromLenSq = fromDir.LengthSquared();
        float toLenSq = toDir.LengthSquared();
        if (fromLenSq <= EpsilonSq || toLenSq <= EpsilonSq)
            return Quaternion.Identity;

        Vector3 f = fromDir / MathF.Sqrt(fromLenSq);
        Vector3 t = toDir / MathF.Sqrt(toLenSq);
        float dot = Math.Clamp(Vector3.Dot(f, t), -1f, 1f);

        if (dot > 0.99999f)
            return Quaternion.Identity;

        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(f.Y) < 0.9f
                ? Vector3.Cross(f, Vector3.UnitY)
                : Vector3.Cross(f, Vector3.UnitX);
            return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(ortho), MathF.PI));
        }

        Vector3 axis = Vector3.Normalize(Vector3.Cross(f, t));
        Quaternion q = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot)));
        return IsFinite(q) ? q : Quaternion.Identity;
    }

    private void EnsureCapacity(int count)
    {
        if (_positions.Length < count)
        {
            int newSize = Math.Max(count, _positions.Length * 2);
            _positions = new Vector3[newSize];
            _solvedWorldMatrices = new Matrix4X4<double>[newSize];
        }

        if (_lengths.Length < Math.Max(1, count - 1))
        {
            _lengths = new float[Math.Max(1, count - 1) * 2];
        }
    }

    private static bool IsFinite(in Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(in Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    private static bool IsFinite(in Vector3D<double> v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsFinite(in Matrix4X4<double> m) =>
        double.IsFinite(m.M11) && double.IsFinite(m.M12) && double.IsFinite(m.M13) && double.IsFinite(m.M14) &&
        double.IsFinite(m.M21) && double.IsFinite(m.M22) && double.IsFinite(m.M23) && double.IsFinite(m.M24) &&
        double.IsFinite(m.M31) && double.IsFinite(m.M32) && double.IsFinite(m.M33) && double.IsFinite(m.M34) &&
        double.IsFinite(m.M41) && double.IsFinite(m.M42) && double.IsFinite(m.M43) && double.IsFinite(m.M44);
}