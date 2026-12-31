using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The contact of a bind. Both hands are held where the surfaces touch: every frame the point where the two are closest is
/// found again and the contact slides toward it along the surfaces, no faster than <see cref="BindComponent.SlideSpeed"/>, and
/// the hands are moved along the contact's normal until the surfaces just meet. So the blades neither pass through each other
/// nor jump, and whoever controls the bind drives the other's back. The hands are kept in the body's own frame, so they go
/// with it as it steps and turns.
/// </summary>
public sealed class BindContactSystem : EntitySystem
{
    [Dependency] private BladeGeometrySystem _blades = default!;

    /// <summary>The blade in that hand, or the forearm: from the grip (or elbow) to the tip (or hand).</summary>
    public bool TrySurface(Entity e, bool left, bool armed, out Vector3D<double> grip, out Vector3D<double> tip, out float radius)
    {
        grip = tip = default; radius = e.Get<BindComponent>().ArmRadius;
        if (armed) return _blades.TryBladeSegment(e, out grip, out tip, out radius, out bool bladeLeft) && bladeLeft == left;
        var arm = CloseQuarters.ArmBones(left);
        var bones = SkeletonHierarchy.BoneMap(e);
        if (!bones.TryGetValue(arm[1], out var elbow) || !bones.TryGetValue(arm[2], out var hand) || !SkeletonHierarchy.IsAlive(elbow) || !SkeletonHierarchy.IsAlive(hand)) return false;
        grip = SkeletonHierarchy.ComputeWorldMatrix(elbow).GetTranslation();
        tip = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation();
        return (tip - grip).LengthSquared > 1e-6;
    }

    /// <summary>Sets the contact up where the two surfaces are now. False when either has none.</summary>
    public bool Begin(BindPair pair)
    {
        ref var a = ref pair.A.Get<BindComponent>();
        ref var b = ref pair.B.Get<BindComponent>();
        if (!TrySurface(pair.A, a.Left, a.Armed, out var a0, out var a1, out _) || !TrySurface(pair.B, b.Left, b.Armed, out var b0, out var b1, out _)) return false;
        Vector3 alongA = (a1 - a0).ToFloat(), alongB = (b1 - b0).ToFloat();
        (a.Fraction, b.Fraction) = BindMath.Closest(Vector3.Zero, alongA, (b0 - a0).ToFloat(), (b1 - a0).ToFloat());
        pair.Normal = BindMath.Normal(alongA, alongB, CloseQuarters.Across(pair.B, pair.A));
        return Hold(pair.A, ref a) && Hold(pair.B, ref b);
    }

    private static bool Hold(Entity e, ref BindComponent bind)
    {
        if (!SkeletonHierarchy.BoneMap(e).TryGetValue(CloseQuarters.ArmBones(bind.Left)[2], out var hand) || !SkeletonHierarchy.IsAlive(hand)) return false;
        var t = e.Get<TransformComponent>();
        var back = Quaternion.Inverse(t.Rotation);
        bind.Hand = bind.HandMet = Vector3.Transform((SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation() - t.Position).ToFloat(), back);
        bind.HandTurn = Quaternion.Normalize(Quaternion.Concatenate(FABRIKSolverSystem.ComputeWorldRotation(hand), back));
        return true;
    }

    /// <summary>One frame of the contact. False once the surfaces have slipped off each other.</summary>
    public bool Step(BindPair pair, float dt)
    {
        ref var a = ref pair.A.Get<BindComponent>();
        ref var b = ref pair.B.Get<BindComponent>();
        if (!TrySurface(pair.A, a.Left, a.Armed, out var a0, out var a1, out float ra) || !TrySurface(pair.B, b.Left, b.Armed, out var b0, out var b1, out float rb)) return false;
        // Measured from A's grip.
        Vector3 alongA = (a1 - a0).ToFloat(), alongB = (b1 - b0).ToFloat(), atB = (b0 - a0).ToFloat();
        var (wantA, wantB) = BindMath.Closest(Vector3.Zero, alongA, atB, atB + alongB);
        a.Fraction = BindMath.Slide(a.Fraction, wantA, a.SlideSpeed * dt, alongA.Length());
        b.Fraction = BindMath.Slide(b.Fraction, wantB, a.SlideSpeed * dt, alongB.Length());
        pair.Normal = BindMath.Normal(alongA, alongB, pair.Normal);
        pair.Gap = Vector3.Distance(alongA * wantA, atB + alongB * wantB) - ra - rb;

        var (moveA, moveB) = BindMath.Correct(alongA * wantA, atB + alongB * wantB, pair.Normal, ra + rb, a.Control, caught: wantA <= 0f || wantB <= 0f);
        float ease = 1f - MathF.Exp(-a.Follow * dt);
        Vector3 drive = -pair.Normal * (a.Control * a.PushSpeed * dt);
        Move(pair.A, ref a, moveA * ease + drive);
        Move(pair.B, ref b, moveB * ease + drive);

        bool pastTip = wantA >= 1f || wantB >= 1f;
        pair.ApartFor = pair.Gap > (pastTip ? a.TipGap : a.SlipGap) ? pair.ApartFor + dt : 0f;
        return pair.ApartFor < a.SlipTime;
    }

    /// <summary>Moves the hand, no further than it may go from where it met and no further than the arm reaches.</summary>
    private static void Move(Entity e, ref BindComponent bind, Vector3 by)
    {
        var t = e.Get<TransformComponent>();
        var back = Quaternion.Inverse(t.Rotation);
        Vector3 hand = bind.HandMet + Limited(bind.Hand + Vector3.Transform(by, back) - bind.HandMet, bind.MaxShift);
        if (CloseQuarters.TryArm(e, bind.Left, out var shoulder, out _, out float arm))
        {
            Vector3 from = Vector3.Transform((shoulder - t.Position).ToFloat(), back);
            hand = from + Limited(hand - from, arm * bind.ArmReach);
        }
        if (float.IsFinite(hand.X + hand.Y + hand.Z)) bind.Hand = hand;
    }

    private static Vector3 Limited(Vector3 v, float most) => v.Length() is var l && l > most ? v * (most / l) : v;

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<BindComponent>()) return;
        var bind = e.Get<BindComponent>();
        if (bind.Weight <= 0f) return;
        var t = e.Get<TransformComponent>();
        CloseQuarters.PlaceHand(ev, bind.Left, t.Position + Vector3.Transform(bind.Hand, t.Rotation).ToDouble(), bind.Weight,
            bind.Armed ? Quaternion.Concatenate(bind.HandTurn, t.Rotation) : null);
    }
}
