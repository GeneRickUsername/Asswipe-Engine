using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Animation;

public sealed partial class AttackAnimationSystem
{
    // Keep the authored roll. Swing the equipped blade onto the authored grip-to-tip
    // axis and account for the different palm offset before FABRIK places the wrist.
    private void SolveBladeWrist(Entity rig, PoseStrikeEffector contact, Matrix4x4 hand,
        float weight, ref FabrikChainSpec spec)
    {
        if (weight <= 0f || !FabrikSolver.TryNormalize(contact.BladeSpan, out var axis) ||
            _strikePoses.HeldBlade(rig) is not { } weapon || weapon.MeleeTip() is not { } tip ||
            NaturalWeaponsComponent.HandBoneOf(rig, weapon.HandBone) != contact.Bone ||
            !Matrix4x4.Decompose(hand, out _, out var wrist, out _)) return;

        var grip = weapon.FindSocket(WeaponSocketKind.Grip);
        var span = tip - (grip?.Position ?? Vector3.Zero);
        var turn = grip?.Rotation is { } q && q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
        if (NaturalWeaponsComponent.WieldsLeft(rig))
        {
            span = WeaponPlacementSystem.FlipX(span);
            turn = WeaponPlacementSystem.FlipX(turn);
        }
        var palm = spec.HasEffectorSocket ? spec.EffectorSocketPosition : Vector3.Zero;
        var palmTurn = spec.HasEffectorSocket ? spec.EffectorSocketRotation : Quaternion.Identity;
        if (grip is { Hand.Length: > 0 } && rig.Has<HandSocketsComponent>() &&
            rig.Get<HandSocketsComponent>().Find(contact.Bone, grip.Hand) is { } socket)
            (palm, palmTurn) = (socket.Position, socket.Rotation);
        if (palmTurn.LengthSquared() < 1e-8f || !FabrikSolver.TryNormalize(span, out var blade)) return;

        var inHand = Quaternion.Concatenate(Quaternion.Inverse(turn), Quaternion.Normalize(palmTurn));
        var posedAxis = Vector3.Transform(blade, Quaternion.Concatenate(inHand, wrist));
        var solve = FabrikSolver.FromToRotation(posedAxis, axis);
        var aligned = Quaternion.Normalize(Quaternion.Concatenate(wrist, solve));
        var world = rig.Get<TransformComponent>().Rotation;
        float blend = Math.Clamp(weight, 0f, 1f);
        var authoredPalm = contact.Tip - contact.BladeSpan;
        spec.TargetPosition += (Vector3.Transform(authoredPalm - Vector3.Transform(palm, aligned), world) * blend).ToDouble();
        spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Slerp(wrist, aligned, blend), world));
        spec.HasTargetRotation = true;
        spec.TargetIsSocket = false;
    }
}
