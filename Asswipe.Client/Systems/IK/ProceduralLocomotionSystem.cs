using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.IK;

public sealed partial class ProceduralLocomotionSystem : EntitySystem
{
    private readonly QueryDescription _locoQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, SkeletonComponent, ProceduralLocomotionComponent>();

    /// <summary>After MeshLoadSystem has spawned the skeleton this frame.</summary>
    public override int Order => 10;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() { }

    private readonly List<Entity> _rigs = new();
    private readonly List<Entity> _invalidRigs = new();
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);

    public override void Update(float deltaTime)
    {
        if (!float.IsNormal(deltaTime) || deltaTime <= 0f)
            return;

        float dt = MathF.Min(deltaTime, 0.1f);

        // Collect first: adding FabrikChainSourceComponent / removing the gait are structural changes.
        _rigs.Clear();
        _invalidRigs.Clear();
        Core.World.Query(in _locoQueryDesc, (Entity rig) => _rigs.Add(rig));

        foreach (var rootEntity in _rigs)
        {
            if (!SkeletonHierarchy.IsAlive(rootEntity)) continue;
            if (!rootEntity.Has<FabrikChainSourceComponent>())
                AddComponent(rootEntity, new FabrikChainSourceComponent { Chains = new List<FabrikChainSpec>() });

            UpdateRig(rootEntity, dt);
        }

        foreach (var rig in _invalidRigs)
            RemoveComponent<ProceduralLocomotionComponent>(rig);
    }

    private void UpdateRig(Entity rootEntity, float dt)
    {
        ref var loco = ref rootEntity.Get<ProceduralLocomotionComponent>();
        if (loco.Limbs == null || loco.Limbs.Count == 0)
            return;

        bool isMoving = loco.MoveSpeed > 0.01f;
        float speedRate = isMoving ? loco.CycleSpeed * MathF.Max(0.25f, loco.MoveSpeed) : 0f;
        loco.CurrentPhase = (loco.CurrentPhase + dt * speedRate) % 1f;
        if (loco.CurrentPhase < 0f || !float.IsFinite(loco.CurrentPhase))
            loco.CurrentPhase = float.IsFinite(loco.CurrentPhase) ? loco.CurrentPhase + 1f : 0f;

        Vector3 flatMove = new(loco.MoveDirection.X, 0f, loco.MoveDirection.Z);
        Vector3 moveDir = flatMove.LengthSquared() > 1e-6f ? Vector3.Normalize(flatMove) : Vector3.UnitZ;
        Vector3 rightDir = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, moveDir));

        // Fresh world transform of the rig (WorldMatrix is only propagated later in Main), kept in double.
        Matrix4X4<double> rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rootEntity);
        if (!SkeletonHierarchy.IsFinite(rootWorld))
            return;

        Vector3D<double> rootPos = rootWorld.GetTranslation();
        Quaternion rootRot = WorldRotation(rootEntity);

        // Bones by name through the parent-child hierarchy.
        SkeletonHierarchy.BuildBoneNameMap(rootEntity, _boneLookup);

        ref var chainSource = ref rootEntity.Get<FabrikChainSourceComponent>();
        chainSource.Chains ??= new List<FabrikChainSpec>(loco.Limbs.Count);

        foreach (var limb in loco.Limbs)
        {
            if (string.IsNullOrWhiteSpace(limb.EndEffectorBone))
                continue;

            if (!_boneLookup.TryGetValue(limb.EndEffectorBone, out Entity effector) || !effector.IsAlive())
            {
                LogError($"[ProceduralLocomotionSystem] Missing bone '{limb.EndEffectorBone}' on entity #{rootEntity.Id}; removing ProceduralLocomotionComponent.");
                _invalidRigs.Add(rootEntity);
                return;
            }

            // A limb without an authored chain gets a 3-joint chain: effector + 2 parent hops (foot <- shin <- thigh,
            // hand <- forearm <- upper_arm). MaxChainLength counts hops, not joints; 3 hops reached the hips/clavicle,
            // so both leg chains rooted at the hips and every leg solve swung the whole body.
            int chainIndex = FindOrCreateChainIndex(ref chainSource, limb.EndEffectorBone, parentHops: 2);

            float phase = (loco.CurrentPhase + limb.PhaseOffset) % 1f;
            if (phase < 0f) phase += 1f;
            Vector3 offset = EvaluateStrideOffset(moveDir, rightDir, rootRot, limb, phase, isMoving);

            if (FabrikSolver.IsFinite(offset))
            {
                var spec = chainSource.Chains[chainIndex];
                spec.TargetPosition = rootPos + offset.ToDouble(); // offset in float, absolute position in double
                chainSource.Chains[chainIndex] = spec;
            }
        }
    }

    private static Quaternion WorldRotation(Entity entity)
    {
        Quaternion q = Quaternion.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
            {
                Quaternion local = current.Get<TransformComponent>().Rotation;
                if (local.LengthSquared() > 1e-12f) q = Quaternion.Concatenate(q, Quaternion.Normalize(local));
            }
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        return q;
    }

    /// <summary>
    /// Reuses a chain (from YAML or an earlier frame) that ends at <paramref name="boneName"/>, or adds an unresolved one
    /// that FABRIKSolverSystem resolves through the hierarchy (<paramref name="parentHops"/> parent hops, so <c>parentHops + 1</c> joints).
    /// </summary>
    private static int FindOrCreateChainIndex(ref FabrikChainSourceComponent source, string boneName, int parentHops)
    {
        for (int i = 0; i < source.Chains.Count; i++)
        {
            if (string.Equals(source.Chains[i].EndEffectorBone, boneName, StringComparison.Ordinal))
                return i;
        }

        source.Chains.Add(new FabrikChainSpec
        {
            EndEffectorBone = boneName,
            MaxChainLength = parentHops,
            Iterations = 10,
            Tolerance = 0.001f,
            TargetRotation = Quaternion.Identity,
            HasTargetRotation = false,
            ResolvedEntities = new List<Entity>(parentHops + 1)
        });
        return source.Chains.Count - 1;
    }

    /// <summary>Stride target relative to the rig's world position.</summary>
    private static Vector3 EvaluateStrideOffset(
        Vector3 forwardDir,
        Vector3 rightDir,
        Quaternion rootRot,
        in ProceduralGaitLimbData limb,
        float phase,
        bool isMoving)
    {
        Vector3 baseOffset = Vector3.Transform(limb.RestLocalOffset, rootRot) + rightDir * limb.LateralOffset;

        if (!isMoving)
            return baseOffset;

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

        return baseOffset + forwardDir * stridePos + Vector3.UnitY * lift;
    }
}

