using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Hands;
using Asswipe.Shared.Prototypes.Hands;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

/// <summary>
/// Runtime FABRIK driver for authored <see cref="HandPositionPrototype"/>s (both Definite and Procedural)
/// attached via <see cref="HandPositionComponent"/>.
/// </summary>
public sealed class HandPositionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -54;

    private float _elapsed;
    private float _dt = 1f / 60f;
    private readonly Dictionary<(Entity, string), (Vector3 Pos, Vector3 Vel)> _springs = new();

    public override void Update(float deltaTime)
    {
        _dt = Math.Clamp(deltaTime, 1f / 240f, 0.05f);
        _elapsed += _dt;
    }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.IkPriority) return;
        var e = ev.RootEntity;
        if (!e.IsAlive() || !e.Has<HandPositionComponent>() || !e.Has<FabrikChainSourceComponent>() || !e.Has<TransformComponent>()) return;

        var comp = e.Get<HandPositionComponent>();
        if (!comp.Enabled) return;

        if (!string.IsNullOrEmpty(comp.RightId) && comp.RightWeight > 0.001f &&
            Proto.TryIndex<HandPositionPrototype>(comp.RightId) is { } rightProto)
        {
            ApplyHand(e, rightProto, "hand.R", leftHand: false, Math.Clamp(comp.RightWeight, 0f, 1f));
        }

        if (!string.IsNullOrEmpty(comp.LeftId) && comp.LeftWeight > 0.001f &&
            Proto.TryIndex<HandPositionPrototype>(comp.LeftId) is { } leftProto)
        {
            ApplyHand(e, leftProto, "hand.L", leftHand: true, Math.Clamp(comp.LeftWeight, 0f, 1f));
        }
    }

    internal void ApplyHand(Entity e, HandPositionPrototype proto, string targetBone, bool leftHand, float weight,
        Vector3D<double>? overrideOrigin = null, Vector3? overrideFocus = null, bool allowCursor = true)
    {
        var rigTx = e.Get<TransformComponent>();
        Vector3D<double> worldRef = overrideOrigin ?? rigTx.Position;

        var ctx = new HandPositionMath.Context
        {
            RigPosition = (rigTx.Position - worldRef).ToFloat(),
            RigRotation = Quaternion.Normalize(rigTx.Rotation),
            Time = _elapsed,
            LeftHand = leftHand
        };

        // Anchor bone transform in local ref frame
        if (!string.IsNullOrEmpty(proto.AnchorBone) && HolsterSystem.TryBone(e, proto.AnchorBone, out var anchorEnt))
        {
            ctx.AnchorPosition = (SkeletonHierarchy.ComputeWorldMatrix(anchorEnt).GetTranslation() - worldRef).ToFloat();
            ctx.AnchorRotation = FABRIKSolverSystem.ComputeWorldRotation(anchorEnt);
            ctx.HasAnchor = true;
        }

        // Camera frame (CharacterRig camera or active EditorViewport camera)
        if (e.Has<CharacterRigComponent>() && e.Get<CharacterRigComponent>().Camera is var cam && SkeletonHierarchy.IsAlive(cam) && cam.Has<TransformComponent>())
        {
            var ct = cam.Get<TransformComponent>();
            ctx.CameraPosition = (ct.Position - worldRef).ToFloat();
            ctx.CameraRotation = Quaternion.Normalize(ct.Rotation);
            ctx.HasCamera = true;
        }

        // Opposite hand live transform
        string oppBone = leftHand ? "hand.R" : "hand.L";
        if (HolsterSystem.TryBone(e, oppBone, out var oppEnt))
        {
            ctx.OppositeHandPosition = (SkeletonHierarchy.ComputeWorldMatrix(oppEnt).GetTranslation() - worldRef).ToFloat();
            ctx.OppositeHandRotation = FABRIKSolverSystem.ComputeWorldRotation(oppEnt);
            ctx.HasOppositeHand = true;
        }

        // Aim direction
        if (e.Has<AimComponent>())
        {
            var aim = e.Get<AimComponent>();
            var aimRot = Quaternion.CreateFromYawPitchRoll(aim.Yaw, aim.Pitch, 0f);
            ctx.AimOrigin = ctx.HasAnchor ? ctx.AnchorPosition : ctx.RigPosition + Vector3.Transform(Vector3.UnitY * 1.35f, ctx.RigRotation);
            ctx.AimDirection = Vector3.Transform(Vector3.UnitZ, aimRot);
            ctx.HasAim = true;
        }

        // Focus position for CursorPlane
        ctx.FocusPosition = overrideFocus ?? (ctx.HasOppositeHand ? ctx.OppositeHandPosition : ctx.RigPosition + Vector3.Transform(new Vector3(0f, 1.35f, 0.35f), ctx.RigRotation));
        ctx.FocusRotation = ctx.HasOppositeHand ? ctx.OppositeHandRotation : ctx.RigRotation;

        // Cursor ray
        if (allowCursor && EditorViewport.TryMouseRay(out var rayOriginW, out var rayDir))
        {
            ctx.CursorRayOrigin = (rayOriginW - worldRef).ToFloat();
            ctx.CursorRayDirection = rayDir;
            ctx.HasCursorRay = true;
        }

        var res = HandPositionMath.Evaluate(proto, in ctx);
        Vector3 finalLocal = res.Position;

        if (res.UseSpring)
        {
            var key = (e, targetBone);
            if (!_springs.TryGetValue(key, out var st) || (st.Pos - res.Position).Length() > 1.5f)
                st = (res.Position, Vector3.Zero);
            HandPositionMath.StepSpring(ref st.Pos, ref st.Vel, res.Position, proto.SpringStiffness, proto.SpringDamping, _dt);
            _springs[key] = st;
            finalLocal = st.Pos;
        }

        Vector3D<double> worldTarget = worldRef + finalLocal.ToDouble();
        Quaternion worldRot = res.Rotation;

        if (weight < 0.999f && HandSockets.TryWorld(e, targetBone, proto.Socket, out var curPos, out var curRot))
        {
            worldTarget = curPos + (worldTarget - curPos) * weight;
            worldRot = Quaternion.Slerp(curRot, worldRot, weight);
        }

        GripEffector.SetHand(e, targetBone, worldTarget, worldRot, proto.Socket, positionOnly: !res.UseRotation, rigidGrip: res.RigidGrip);

        // Apply optional authored elbow pole
        if (res.Pole is { } poleLocal && e.Get<FabrikChainSourceComponent>().Chains is { } chains)
        {
            Vector3D<double> poleWorld = worldRef + poleLocal.ToDouble();
            for (int i = 0; i < chains.Count; i++)
            {
                if (!string.Equals(chains[i].EndEffectorBone, targetBone, StringComparison.Ordinal)) continue;
                var spec = chains[i];
                spec.PolePosition = poleWorld;
                spec.HasPole = true;
                chains[i] = spec;
            }
        }
    }
}
