using Arch.Core.Extensions;
using Asswipe.Systems.IK;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Client.Systems.Inventory.CloseLook;
using Asswipe.Shared.Items;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Carry the sighted weapon and its gripping hands through motion between pose evaluation and arm IK.</summary>
public sealed class SightedGripSystem : EntitySystem
{
    [Dependency] private CharacterRigSystem _camera = default!;

    [Event]
    public void BeforeGrips(ref BeforeGripSolveEvent ev)
    {
        var rig = ev.Rig;
        if (!rig.Has<AimComponent>() || !rig.Has<CharacterRigComponent>() || !rig.Has<TransformComponent>()) return;
        ref var aim = ref rig.Get<AimComponent>();
        var camera = rig.Get<CharacterRigComponent>();
        if (!aim.Initialized || camera.FirstBlend <= 0f && !aim.OnSights) return;
        var body = rig.Get<TransformComponent>();
        var up = Vector3.Transform(Vector3.UnitY, body.Rotation);
        var look = CharacterRigSystem.AimRotation(up, aim.Yaw, aim.Pitch);
        var forward = Vector3.Transform(Vector3.UnitZ, look);
        var anchor = HeadTarget(rig, camera, up, look);
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        // The spine can stop short. Use the actual eye before either palm is solved.
        if (BodySenses.TrySightEye(rig, out var eye))
        foreach (var head in chains)
        {
            if (!head.Claimed || head.EndEffectorBone != eye.Bone || head.ContactOffset == null ||
                head.ResolvedEntities is not { Count: > 0 } links || !SkeletonHierarchy.IsAlive(links[^1])) continue;
            var bone = links[^1];
            var actual = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation()
                + Vector3.Transform(eye.Offset, FABRIKSolverSystem.ComputeWorldRotation(bone)).ToDouble();
            float t = camera.FirstBlend;
            if (t > 0f && camera.MachineBlend <= 0f && SkeletonHierarchy.IsAlive(camera.Camera))
            {
                ref var viewTransform = ref camera.Camera.Get<TransformComponent>();
                viewTransform.Position += (actual - anchor) * (t * t * (3f - 2f * t));
                viewTransform.WorldMatrix = viewTransform.LocalMatrix;
                _camera.TraceAim(rig, camera, ref aim, viewTransform.Position, forward);
            }
            anchor = actual;
            break;
        }

        if (!aim.OnSights || aim.Zoom <= 0f || !rig.Has<FirearmViewComponent>()) return;
        ref var view = ref rig.Get<FirearmViewComponent>();
        if (!view.SocketAimed || view.FollowHand || view.Close > 0f) return;
        var line = AimLine(aim, anchor, Vector3.Transform(Vector3.UnitZ, look));
        var turn = Quaternion.Slerp(Quaternion.Identity, FabrikSolver.FromToRotation(view.AimLine, line), aim.Zoom);
        var def = FirearmSystem.DefinitionFor(rig, Proto);
        if (def == null) return;
        var old = view.AimEye;
        var next = old + (anchor - old) * aim.Zoom;
        Vector3D<double> Move(Vector3D<double> point) => next + Vector3.Transform((point - old).ToFloat(), turn).ToDouble();
        var grip = Move(view.GripPosition);
        for (int i = 0; i < chains.Count; i++)
        {
            var chain = chains[i];
            if (!chain.Claimed || !chain.RigidGrip) continue;
            chain.TargetPosition = Move(chain.TargetPosition);
            chain.TargetRotation = Quaternion.Normalize(turn * chain.TargetRotation);
            chains[i] = chain;
        }
        view.AimEye = next;
        view.AimLine = line;
        view.AimPoint = aim.Target;
        view.GripPosition = grip;
        view.GripRotation = Quaternion.Normalize(turn * view.GripRotation);
        view.StillPosition = Move(view.StillPosition);
        view.StillRotation = Quaternion.Normalize(turn * view.StillRotation);
        view.SightPosition = Move(view.SightPosition);
        view.SightDirection = Vector3.Transform(view.SightDirection, turn);
        view.SupportHand = Move(view.SupportHand);
    }

    internal static Vector3D<double> HeadTarget(Entity owner, in CharacterRigComponent rig, Vector3 up, Quaternion look)
    {
        // Always sight weapons directly from the working right eye (falling back to left eye if right eye is lost)
        if (owner.Has<TransformComponent>() && CloseLookView.TryWorldEyes(owner, in rig, out var rightEye, preferRightEye: true))
            return rightEye;
        var forward = Vector3.Transform(Vector3.UnitZ, look);
        var offset = CharacterRigSystem.ViewOffset(owner, rig, up, look) - forward * CharacterRigSystem.EyeClearance;
        return owner.Get<TransformComponent>().Position + offset.ToDouble();
    }

    internal static Vector3 AimLine(in AimComponent aim, Vector3D<double> head, Vector3 forward) =>
        aim.Initialized && FabrikSolver.TryNormalize((aim.Target - head).ToFloat(), out var line) &&
        Vector3.Dot(line, forward) > 0f ? line : forward;
}
