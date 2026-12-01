using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using BepuUtilities;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.IK;

public sealed partial class ProceduralLocomotionSystem : EntitySystem
{
    private readonly QueryDescription _locoQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, SkeletonComponent, ProceduralLocomotionComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;

        Core.World.Query(in _locoQueryDesc, (Entity rootEntity, ref TransformComponent rootTransform, ref SkeletonComponent skeleton, ref ProceduralLocomotionComponent loco) =>
        {
            if (loco.Limbs == null || loco.Limbs.Count == 0) return;

            bool isMoving = loco.MoveSpeed > 0.01f;
            float speedRate = isMoving ? loco.CycleSpeed * MathF.Max(0.25f, loco.MoveSpeed) : 0f;
            loco.CurrentPhase = (loco.CurrentPhase + deltaTime * speedRate) % 1f;
            if (loco.CurrentPhase < 0f) loco.CurrentPhase += 1f;

            Vector3 moveDir = loco.MoveDirection.LengthSquared() > 1e-6f
                ? Vector3.Normalize(new Vector3(loco.MoveDirection.X, 0f, loco.MoveDirection.Z))
                : Vector3.UnitZ;
            if (moveDir.LengthSquared() < 1e-6f) moveDir = Vector3.UnitZ;

            Vector3 rightDir = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, moveDir));
            Vector3 rootPos = rootTransform.WorldMatrix.GetTranslation().ToFloat();
            Quaternion<double> rootRotD = rootTransform.Rotation.ToDouble();
            Quaternion rootRot = new Quaternion((float)rootRotD.X, (float)rootRotD.Y, (float)rootRotD.Z, (float)rootRotD.W);

            // Index bone entities once per root
            Dictionary<string, Entity>? boneLookup = null;
            if (skeleton.BoneEntities != null && skeleton.BoneEntities.Length > 0)
            {
                boneLookup = new Dictionary<string, Entity>(skeleton.BoneEntities.Length, StringComparer.Ordinal);
                foreach (var bone in skeleton.BoneEntities)
                {
                    if (!bone.IsAlive() || !bone.Has<BoneComponent>()) continue;
                    string name = bone.Get<BoneComponent>().BoneName;
                    if (!string.IsNullOrEmpty(name))
                        boneLookup[name] = bone;
                }
            }

            foreach (var limb in loco.Limbs)
            {
                if (boneLookup == null || string.IsNullOrEmpty(limb.EndEffectorBone)) continue;
                if (!boneLookup.TryGetValue(limb.EndEffectorBone, out Entity effector)) continue;
                if (!effector.IsAlive() || !effector.Has<IKChainComponent>()) continue;

                float phase = (loco.CurrentPhase + limb.PhaseOffset) % 1f;
                Vector3 targetWorldPos = EvaluateStridePoint(rootPos, moveDir, rightDir, rootRot, limb, phase, isMoving);

                ref var ik = ref effector.Get<IKChainComponent>();
                ik.TargetPosition = targetWorldPos;

                // Keep TargetEntity in sync if a target entity is bound
                if (ik.TargetEntity != default && ik.TargetEntity.IsAlive() && ik.TargetEntity.Has<TransformComponent>())
                {
                    ref var targetTr = ref ik.TargetEntity.Get<TransformComponent>();
                    targetTr.Position = targetWorldPos.ToDouble();
                    if (!ik.TargetEntity.Has<TransformDirtyComponent>())
                        AddComponent(ik.TargetEntity, new TransformDirtyComponent());
                }
            }
        });
    }

    private static Vector3 EvaluateStridePoint(Vector3 rootPos, Vector3 forwardDir, Vector3 rightDir, Quaternion rootRot, in ProceduralGaitLimbData limb, float phase, bool isMoving)
    {
        Vector3 baseOffset = Vector3.Transform(limb.RestLocalOffset, rootRot) + rightDir * limb.LateralOffset;

        if (!isMoving)
            return rootPos + baseOffset;

        // [0.0 .. 0.5] = stance phase (foot slides back along ground)
        // [0.5 .. 1.0] = swing phase (foot lifts in an arc and steps forward)
        float stridePos;
        float lift = 0f;

        if (phase < 0.5f)
        {
            float t = phase / 0.5f; // 0 -> 1
            stridePos = float.Lerp(limb.StrideLength * 0.5f, -limb.StrideLength * 0.5f, t);
        }
        else
        {
            float t = (phase - 0.5f) / 0.5f; // 0 -> 1
            stridePos = float.Lerp(-limb.StrideLength * 0.5f, limb.StrideLength * 0.5f, t);
            lift = MathF.Sin(t * MathF.PI) * limb.StrideHeight;
        }

        return rootPos + baseOffset + forwardDir * stridePos + Vector3.UnitY * lift;
    }
}