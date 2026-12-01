using System;
using System.Collections.Generic;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems.IK;

public sealed partial class FABRIKSolverSystem : EntitySystem
{
    private const float EpsilonSq = 1e-10f;

    private readonly QueryDescription _ikQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, IKChainComponent>();

    private readonly List<Entity> _chainBuffer = new(16);
    private Vector3[] _positions = new Vector3[16];
    private float[] _lengths = new float[15];
    private Matrix4X4<double>[] _solvedWorldMatrices = new Matrix4X4<double>[16];

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _ikQueryDesc, (Entity endEffector, ref TransformComponent _, ref IKChainComponent ik) =>
        {
            SolveChain(endEffector, ref ik);
        });
    }

    private void SolveChain(Entity endEffector, ref IKChainComponent ik)
    {
        if (ik.ChainLength <= 0 || !endEffector.IsAlive()) return;

        // 1. Gather Chain Entities (Effector -> Root)
        _chainBuffer.Clear();
        Entity current = endEffector;

        for (int i = 0; i <= ik.ChainLength; i++)
        {
            if (current == Entity.Null || !current.IsAlive() || !current.Has<TransformComponent>())
                break;

            _chainBuffer.Add(current);

            if (!current.Has<ParentComponent>())
                break;

            Entity nextParent = current.Get<ParentComponent>().Parent;
            if (nextParent == Entity.Null || nextParent == current || _chainBuffer.Contains(nextParent))
                break;

            current = nextParent;
        }

        int boneCount = _chainBuffer.Count;
        if (boneCount < 2) return;

        // Order chain from Root (0) to End-Effector (boneCount - 1)
        _chainBuffer.Reverse();
        EnsureCapacity(boneCount);

        float totalLength = 0f;
        for (int i = 0; i < boneCount; i++)
        {
            _positions[i] = _chainBuffer[i].Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
            if (i > 0)
            {
                float segLen = Vector3.Distance(_positions[i - 1], _positions[i]);
                _lengths[i - 1] = segLen;
                totalLength += segLen;
            }
        }

        if (totalLength <= 1e-6f) return;

        bool hasValidTarget = ik.TargetEntity != Entity.Null &&
                              ik.TargetEntity.IsAlive() &&
                              ik.TargetEntity.Has<TransformComponent>();

        Vector3 targetPos = hasValidTarget
            ? ik.TargetEntity.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat()
            : ik.TargetPosition;

        Vector3 rootPos = _positions[0];
        float distToTarget = Vector3.Distance(rootPos, targetPos);
        int iterations = ik.Iterations > 0 ? ik.Iterations : 10;
        float tolerance = ik.Tolerance > 0f ? ik.Tolerance : 0.001f;

        // 2. Unreachable Case: Stretch straight toward target
        if (distToTarget >= totalLength)
        {
            Vector3 fallbackDir = Vector3.UnitZ;
            for (int i = 0; i < boneCount - 1; i++)
            {
                Vector3 toTarget = targetPos - _positions[i];
                if (toTarget.LengthSquared() > EpsilonSq)
                    fallbackDir = Vector3.Normalize(toTarget);

                _positions[i + 1] = _positions[i] + fallbackDir * _lengths[i];
            }
        }
        else
        {
            // 3. Reachable Case: FABRIK Backward & Forward Passes
            for (int iter = 0; iter < iterations; iter++)
            {
                if (Vector3.Distance(_positions[boneCount - 1], targetPos) <= tolerance)
                    break;

                // Backward reach: End-Effector -> Root
                _positions[boneCount - 1] = targetPos;
                for (int i = boneCount - 2; i >= 0; i--)
                {
                    Vector3 delta = _positions[i] - _positions[i + 1];
                    float lenSq = delta.LengthSquared();
                    Vector3 dir = lenSq > EpsilonSq ? delta / MathF.Sqrt(lenSq) : Vector3.UnitY;

                    _positions[i] = _positions[i + 1] + dir * _lengths[i];
                    ApplyConstraints(_chainBuffer, _positions, i);
                }

                // Forward reach: Root -> End-Effector
                _positions[0] = rootPos;
                for (int i = 0; i < boneCount - 1; i++)
                {
                    Vector3 delta = _positions[i + 1] - _positions[i];
                    float lenSq = delta.LengthSquared();
                    Vector3 dir = lenSq > EpsilonSq ? delta / MathF.Sqrt(lenSq) : Vector3.UnitY;

                    _positions[i + 1] = _positions[i] + dir * _lengths[i];
                    ApplyConstraints(_chainBuffer, _positions, i);
                }
            }
        }

        // 4. Write Solved Transforms Back to Entities
        ApplySolvedTransforms(_chainBuffer, _positions, boneCount);
    }

    private void ApplyConstraints(List<Entity> chain, Vector3[] positions, int index)
    {
        if (index <= 0 || index >= chain.Count - 1) return;

        Entity entity = chain[index];
        if (!entity.IsAlive() || !entity.Has<IKJointConstraintComponent>()) return;

        ref readonly var constraint = ref entity.Get<IKJointConstraintComponent>();
        if (constraint.Type != IKConstraintType.Cone) return;

        Vector3 parentVec = positions[index] - positions[index - 1];
        Vector3 childVec = positions[index + 1] - positions[index];

        float parentLenSq = parentVec.LengthSquared();
        float childLenSq = childVec.LengthSquared();
        if (parentLenSq <= EpsilonSq || childLenSq <= EpsilonSq) return;

        Vector3 parentDir = parentVec / MathF.Sqrt(parentLenSq);
        Vector3 currentDir = childVec / MathF.Sqrt(childLenSq);

        float maxRadians = constraint.MaxAngleDegrees * (MathF.PI / 180f);
        float dot = Math.Clamp(Vector3.Dot(parentDir, currentDir), -1f, 1f);
        float currentAngle = MathF.Acos(dot);

        if (currentAngle > maxRadians)
        {
            Vector3 axis = Vector3.Cross(parentDir, currentDir);
            float axisLenSq = axis.LengthSquared();
            if (axisLenSq <= EpsilonSq) return;

            Vector3 normAxis = axis / MathF.Sqrt(axisLenSq);
            Quaternion limitRot = Quaternion.CreateFromAxisAngle(normAxis, maxRadians);
            Vector3 constrainedDir = Vector3.Transform(parentDir, limitRot);

            float segmentLength = MathF.Sqrt(childLenSq);
            positions[index + 1] = positions[index] + constrainedDir * segmentLength;
        }
    }

    private void ApplySolvedTransforms(List<Entity> chain, Vector3[] worldPositions, int boneCount)
    {
        for (int i = 0; i < boneCount; i++)
        {
            Entity entity = chain[i];
            if (!entity.IsAlive() || !entity.Has<TransformComponent>()) continue;

            ref var transform = ref entity.Get<TransformComponent>();
            Vector3D<double> posD = worldPositions[i].ToDouble();

            if (i == 0)
            {
                if (entity.TryGet<ParentComponent>(out var p) &&
                    p.Parent != Entity.Null &&
                    p.Parent.IsAlive() &&
                    p.Parent.Has<TransformComponent>())
                {
                    Matrix4X4<double> parentWorld = p.Parent.Get<TransformComponent>().WorldMatrix;
                    if (Matrix4X4.Invert(parentWorld, out Matrix4X4<double> invParent))
                    {
                        transform.Position = Vector3D.Transform(posD, invParent);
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
                Matrix4X4<double> parentSolvedWorld = _solvedWorldMatrices[i - 1];
                if (Matrix4X4.Invert(parentSolvedWorld, out Matrix4X4<double> invParent))
                {
                    transform.Position = Vector3D.Transform(posD, invParent);
                }
                else
                {
                    transform.Position = posD;
                }

                if (i < boneCount - 1)
                {
                    Vector3 childWorldPos = worldPositions[i + 1];
                    Vector3 toChildWorld = childWorldPos - worldPositions[i];
                    if (toChildWorld.LengthSquared() > EpsilonSq)
                    {
                        Vector3 toChildDir = Vector3.Normalize(toChildWorld);
                        Quaternion aimRot = Quaternion.Normalize(
                            QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitZ, toChildDir)
                        );
                        transform.Rotation = aimRot;
                    }
                }
            }

            // Build solved world matrix for subsequent child bones in this chain
            var localRotMat = Matrix4X4.CreateFromQuaternion(transform.Rotation.ToDouble());
            var localScaleMat = Matrix4X4.CreateScale(transform.Scale.ToDouble());
            var localTransMat = Matrix4X4.CreateTranslation(transform.Position);
            var localMat = localScaleMat * localRotMat * localTransMat;

            if (i == 0 &&
                entity.TryGet<ParentComponent>(out var parentComp) &&
                parentComp.Parent != Entity.Null &&
                parentComp.Parent.IsAlive() &&
                parentComp.Parent.Has<TransformComponent>())
            {
                _solvedWorldMatrices[i] = localMat * parentComp.Parent.Get<TransformComponent>().WorldMatrix;
            }
            else if (i > 0)
            {
                _solvedWorldMatrices[i] = localMat * _solvedWorldMatrices[i - 1];
            }
            else
            {
                _solvedWorldMatrices[i] = localMat;
            }

            if (!entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
        }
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
}