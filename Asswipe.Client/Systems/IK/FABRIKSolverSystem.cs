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
    // Arch: Declarative query description for IK chains
    private readonly QueryDescription _ikQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, IKChainComponent>();

    // Route execution to the PostPhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Arch query execution over all entities with an IK chain component
        Core.World.Query(in _ikQueryDesc, (Entity endEffector, ref TransformComponent _, ref IKChainComponent ik) =>
        {
            SolveChain(endEffector, ref ik);
        });
    }

    private void SolveChain(Entity endEffector, ref IKChainComponent ik)
    {
        if (ik.ChainLength <= 0) return;

        // 1. Gather Chain Entities & Initial World Positions
        List<Entity> chain = new(ik.ChainLength + 1);
        Entity current = endEffector;

        for (int i = 0; i <= ik.ChainLength; i++)
        {
            if (current == default || !current.Has<TransformComponent>()) break;
            chain.Add(current);

            if (current.Has<ParentComponent>())
                current = current.Get<ParentComponent>().Parent;
        }

        int boneCount = chain.Count;
        if (boneCount < 2) return;

        // Order chain from Root (0) to End-Effector (N-1)
        chain.Reverse();

        Vector3[] positions = new Vector3[boneCount];
        float[] lengths = new float[boneCount - 1];
        float totalLength = 0f;

        for (int i = 0; i < boneCount; i++)
        {
            positions[i] = chain[i].Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat();
            if (i > 0)
            {
                lengths[i - 1] = Vector3.Distance(positions[i - 1], positions[i]);
                totalLength += lengths[i - 1];
            }
        }

        // Determine Target Position
        bool hasValidTarget = ik.TargetEntity != default && ik.TargetEntity.Has<TransformComponent>();
        Vector3 targetPos = hasValidTarget
            ? ik.TargetEntity.Get<TransformComponent>().WorldMatrix.GetTranslation().ToFloat()
            : ik.TargetPosition;

        Vector3 rootPos = positions[0];
        float distToTarget = Vector3.Distance(rootPos, targetPos);

        // 2. Unreachable Case: Stretch straight towards target
        if (distToTarget >= totalLength)
        {
            for (int i = 0; i < boneCount - 1; i++)
            {
                Vector3 dir = Vector3.Normalize(targetPos - positions[i]);
                positions[i + 1] = positions[i] + dir * lengths[i];
            }
        }
        else
        {
            // 3. Reachable Case: Perform FABRIK Iterations
            for (int iter = 0; iter < ik.Iterations; iter++)
            {
                // Check tolerance
                if (Vector3.Distance(positions[^1], targetPos) <= ik.Tolerance) break;

                // --- STAGE 1: BACKWARD REACH (Effector -> Root) ---
                positions[^1] = targetPos;
                for (int i = boneCount - 2; i >= 0; i--)
                {
                    Vector3 dir = Vector3.Normalize(positions[i] - positions[i + 1]);
                    positions[i] = positions[i + 1] + dir * lengths[i];

                    // Apply rotational constraints during backward pass
                    ApplyConstraints(chain, positions, i);
                }

                // --- STAGE 2: FORWARD REACH (Root -> Effector) ---
                positions[0] = rootPos; // Re-anchor root
                for (int i = 0; i < boneCount - 1; i++)
                {
                    Vector3 dir = Vector3.Normalize(positions[i + 1] - positions[i]);
                    positions[i + 1] = positions[i] + dir * lengths[i];

                    // Apply rotational constraints during forward pass
                    ApplyConstraints(chain, positions, i);
                }
            }
        }

        // 4. Write Calculated Positions Back to Arch Entities as Local Transforms
        ApplyPositionsToEntities(chain, positions);
    }

    private void ApplyConstraints(List<Entity> chain, Vector3[] positions, int index)
    {
        Entity entity = chain[index];
        if (!entity.Has<IKJointConstraintComponent>()) return;

        ref readonly var constraint = ref entity.Get<IKJointConstraintComponent>();

        if (constraint.Type == IKConstraintType.Cone && index > 0)
        {
            // Restrict angular deflection relative to parent bone vector
            Vector3 parentDir = Vector3.Normalize(positions[index] - positions[index - 1]);
            Vector3 currentDir = Vector3.Normalize(positions[index + 1] - positions[index]);

            float maxRadians = constraint.MaxAngleDegrees * (MathF.PI / 180f);
            float currentAngle = MathF.Acos(Math.Clamp(Vector3.Dot(parentDir, currentDir), -1f, 1f));

            if (currentAngle > maxRadians)
            {
                // Clamp direction vector to cone edge
                Vector3 axis = Vector3.Cross(parentDir, currentDir);
                if (axis.LengthSquared() < 1e-6f) return;

                Quaternion limitRot = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), maxRadians);
                Vector3 constrainedDir = Vector3.Transform(parentDir, limitRot);

                float segmentLength = Vector3.Distance(positions[index], positions[index + 1]);
                positions[index + 1] = positions[index] + constrainedDir * segmentLength;
            }
        }
    }

    private void ApplyPositionsToEntities(List<Entity> chain, Vector3[] worldPositions)
    {
        for (int i = 0; i < chain.Count; i++)
        {
            Entity entity = chain[i];
            ref var transform = ref entity.Get<TransformComponent>();

            if (i == 0)
            {
                // Root keeps its world position, or local relative to parent if it has one
                Entity? parent = null;

                if (entity.TryGet<ParentComponent>(out var p))
                    parent = p.Parent; // Replace with custom parent lookup if needed
                if (parent is { } && parent.Value.Has<TransformComponent>())
                {
                    Matrix4X4<double> parentWorld = parent.Value.Get<TransformComponent>().WorldMatrix;
                    Matrix4X4.Invert(parentWorld, out Matrix4X4<double> invParent);
                    transform.Position = Vector3D.Transform(worldPositions[i].ToDouble(), invParent);
                }
                else
                {
                    transform.Position = worldPositions[i].ToDouble();
                }
            }
            else
            {
                // Convert solved world position into local offset relative to parent bone
                Matrix4X4<double> parentWorld = chain[i - 1].Get<TransformComponent>().WorldMatrix;
                Matrix4X4.Invert(parentWorld, out Matrix4X4<double> invParent);
                transform.Position = Vector3D.Transform(worldPositions[i].ToDouble(), invParent);

                // Compute local rotation facing child position
                Vector3 localTargetDir = Vector3.Normalize(transform.Position.ToFloat());
                if (localTargetDir.LengthSquared() > 1e-6f)
                {
                    transform.Rotation = Quaternion.Normalize(
                        QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitZ, localTargetDir)
                    );
                }
            }

            // Flag entity so TransformObserverSystem updates matrices (Arch: Add or set component)
            if (!entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
        }
    }
}