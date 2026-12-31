using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Puts a held bow up while it is aimed or drawn: the arrow on the line from the face to the aim point, one hand on the grip and the other on the
/// string, which it takes back with it. The hands hold the bow's Grip and Nock sockets, and the nock is a bone, so the arrow's end, the
/// string and the fingers are always at one place. Placed at the IkPriority stage through <see cref="HolsterSystem"/>, as FirearmViewSystem is.
/// </summary>
public sealed class BowViewSystem : EntitySystem
{
    [Dependency] private WeaponRigSystem _rigs = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 21;

    public void PoseRig(Entity e, float deltaTime)
    {
        if (!e.Has<NaturalWeaponsComponent>() || !e.Has<AimSocketsComponent>() || !e.Has<CombatActionComponent>()) return;
        var item = new WeaponView(e).Held;
        var def = SkeletonHierarchy.IsAlive(item) && item.Has<WeaponItemComponent>() ? Proto.TryIndex<WeaponDefinitionPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;
        var state = e.Get<CombatActionComponent>().State;
        bool bow = def?.Bow != null && state != CombatActionState.Swapping;
        if (!bow && !e.Has<BowViewComponent>()) return;
        if (!e.Has<BowViewComponent>()) AddComponent(e, new BowViewComponent());

        var sockets = e.Get<AimSocketsComponent>();
        var aim = e.Has<AimComponent>() ? e.Get<AimComponent>() : default;
        bool up = bow && (aim.Aiming || state == CombatActionState.Drawing);
        ref var view = ref e.Get<BowViewComponent>();
        float before = view.Raised;
        view.Raised = Math.Clamp(view.Raised + (up ? 1f : -1f) * deltaTime / MathF.Max(0.01f, sockets.BowRaise), 0f, 1f);
        if (!bow || view.Raised <= 0f || _rigs.ModelOf(def!) is not { } model)
        {
            if (before > 0f) FirearmViewSystem.ReleaseHands(e);
            if (!bow) RemoveComponent<BowViewComponent>(e);
            return;
        }
        float raised = view.Raised * view.Raised * (3f - 2f * view.Raised);

        var grip = def!.FindSocket(WeaponSocketKind.Grip);
        var nock = def.FindSocket(WeaponSocketKind.Nock);
        var frame = PoseAuthoring.GetRigFrame(e);
        if (grip == null || nock == null || !FirearmViewSystem.TrySocket(e, frame, sockets.Eye, out var eye) || !FirearmViewSystem.TrySocket(e, frame, sockets.Shoulder, out var shoulder)) return;

        Vector3 bodyUp = Vector3.Transform(Vector3.UnitY, frame.Rotation);
        Vector3 dir = aim.Initialized && FabrikSolver.TryNormalize(aim.Direction, out var d) ? d : Vector3.Transform(Vector3.UnitZ, frame.Rotation);
        Vector3 across = FabrikSolver.TryNormalize(Vector3.Cross(dir, bodyUp), out var r) ? r : Vector3.Transform(-Vector3.UnitX, frame.Rotation);
        Vector3 above = Vector3.Cross(across, dir);

        // The arrow lies from where the string's hand comes to, to the aim point.
        Vector3 anchor = across * sockets.Anchor.X + above * sockets.Anchor.Y + dir * sockets.Anchor.Z; // from the eye
        Vector3 point = aim.Initialized ? (aim.Target - eye).ToFloat() : dir * 50f;
        if (!FabrikSolver.IsFinite(point) || Vector3.Dot(point, dir) < sockets.MinConvergence) point = dir * sockets.MinConvergence;
        if (!FabrikSolver.TryNormalize(point - anchor, out var line)) line = dir;
        Quaternion look = FirearmViewSystem.LookRotation(line, bodyUp);

        // At full draw the nock is at the anchor; the bow comes nearer when the arm can't reach that far.
        Vector3 origin = anchor + line * (def.Function.DrawLength - nock.Position.Z) - above * nock.Position.Y;
        Vector3 gripAt = origin + Vector3.Transform(grip.Position, look), from = (shoulder - eye).ToFloat();
        if (FirearmViewSystem.TryArmReach(e, def.HandBone, out float reach))
        {
            reach *= Math.Clamp(sockets.ReachUse, 0.5f, 1f);
            Vector3 c = gripAt - from;
            float b = Vector3.Dot(c, line), over = b * b - c.LengthSquared() + reach * reach;
            float back = over > 0f ? MathF.Min(0f, -b + MathF.Sqrt(over)) : MathF.Min(0f, -b);
            gripAt += line * back;
            origin += line * back;
        }

        // On the way up it comes from where the hand has it.
        var gripWorld = eye + gripAt.ToDouble();
        Quaternion gripTurn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(grip.Rotation), look));
        if (raised < 1f && HandSockets.TryWorld(e, def.HandBone, grip.Hand, out var low, out var lowTurn))
        {
            gripWorld = Vector3D.Lerp(low, gripWorld, (double)raised);
            gripTurn = Quaternion.Slerp(lowTurn, gripTurn, raised);
            look = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(Quaternion.Normalize(grip.Rotation)), gripTurn));
        }
        Asswipe.Client.Systems.Hands.GripEffector.SetHand(e, def.HandBone, gripWorld, gripTurn, grip.Hand);

        if (item.Get<WeaponItemComponent>().Ammo <= 0 && state != CombatActionState.Drawing) return;
        var (at, turn) = model.Skeleton.Socket(nock, _rigs.PoseOf(e, item, def, model));
        var onString = gripWorld + Vector3.Transform(at - grip.Position, look).ToDouble();
        Quaternion stringTurn = Quaternion.Normalize(Quaternion.Concatenate(turn, look));
        if (raised < 1f && HandSockets.TryWorld(e, def.SupportBone, nock.Hand, out var free, out var freeTurn))
        {
            onString = Vector3D.Lerp(free, onString, (double)raised);
            stringTurn = Quaternion.Slerp(freeTurn, stringTurn, raised);
        }
        Asswipe.Client.Systems.Hands.GripEffector.SetHand(e, def.SupportBone, onString, stringTurn, nock.Hand);
    }
}
