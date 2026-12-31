using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Out of guard, binds and grapples in the Arena between the player and a foe with no brain. A strike at nothing costs the
/// guard and its return gives it back; two swords meet and bind, stay in touch, and are fought over; a free hand takes the
/// foe's sword wrist. Then all three at once. Every check prints a RESULT line (see <see cref="CloseQuartersTests"/>).
/// </summary>
[Scenario("close-quarters", Small = true)]
public static class CloseQuartersScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static float Dt => ScenarioApp.LastDelta;
    static ref CombatActionComponent Act(in Entity e) => ref e.Get<CombatActionComponent>();
    static bool Free(Entity e, AttackLimb limb) => CombatRules.LimbFree(e, limb);

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 40; i++) yield return null;
        var p = sp.PlayerEntity;
        var foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) =>
        {
            if (foe == Entity.Null && !e.Get<AiComponent>().DrawOnly && NaturalWeaponsComponent.UnarmedOf(e).Id == "Fists") foe = e;
        });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null && p.Has<BindComponent>() && foe.Has<GuardRecoveryComponent>());
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        // Everyone else stands well out of it.
        var others = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>(), (Entity e) => { if (e != p && e != foe) others.Add(e); });
        Sys<AiSystem>().Active = false;
        Sys<WoundCareSystem>().Enabled = false;

        var (combat, binds, grips, clinch) = (Sys<CombatActionSystem>(), Sys<BindSystem>(), Sys<GripSystem>(), Sys<ClinchSystem>());
        var spot = p.Get<TransformComponent>().Position.ToFloat();
        float yaw = MathF.PI / 2f, gap = 6f;
        void Hold()
        {
            BalanceScenarios.Place(p, spot, yaw);
            BalanceScenarios.Place(foe, spot + Vector3.UnitX * gap, yaw + MathF.PI);
            for (int i = 0; i < others.Count; i++) if (others[i].IsAlive()) BalanceScenarios.Place(others[i], spot + new Vector3(3f * i, 0f, 40f), yaw);
        }
        IEnumerator Until(Func<bool> done, float most)
        {
            for (float t = 0; t < most && !done(); t += Dt) { Hold(); yield return null; }
        }
        void Lose(Entity e, OutOfGuardCause cause) { var ev = new OutOfGuardEvent(cause, Entity.Null); EventBus.Raise(e, ref ev); }

        // ------------------------------------------------------------------ out of guard
        Act(p).AutoDefend = Act(foe).AutoDefend = false;
        for (var w = Until(() => false, 0.6f); w.MoveNext();) yield return null;
        var before = combat.ModifiersOf(p);
        Act(p).Intent.Attack = true;
        for (var w = Until(() => GuardRecoverySystem.IsOut(p), 2f); w.MoveNext();) yield return null;
        var during = combat.ModifiersOf(p);
        Report.Check("guard.missed", GuardRecoverySystem.IsOut(p) && p.Get<GuardRecoveryComponent>().Cause == OutOfGuardCause.MissedStrike
            && during.AttackRoll == before.AttackRoll - 1 && during.DefenseRoll == before.DefenseRoll - 1,
            $"after a strike at nothing: attack {before.AttackRoll} to {during.AttackRoll}, defense {before.DefenseRoll} to {during.DefenseRoll}");
        Lose(p, OutOfGuardCause.Parried);
        Report.Check("guard.no-stack", combat.ModifiersOf(p).AttackRoll == during.AttackRoll, $"lost twice: attack {combat.ModifiersOf(p).AttackRoll}");
        for (var w = Until(() => !GuardRecoverySystem.IsOut(p), 3f); w.MoveNext();) yield return null;
        Report.Check("guard.recovers", !GuardRecoverySystem.IsOut(p) && combat.ModifiersOf(p).AttackRoll == before.AttackRoll, "back in guard, no penalty");
        void Blocked(float by) { var ev = new HitDefendedEvent(p, foe, "hand.R", DefenseOutcome.Blocked, DamageType.Blunt, 1f, by); EventBus.Send(ref ev); }
        float threshold = p.Get<GuardRecoveryComponent>().BlockDisplacement;
        Blocked(threshold * 0.5f);
        bool steady = !GuardRecoverySystem.IsOut(p);
        Blocked(threshold * 1.5f);
        Report.Check("guard.displaced", steady && GuardRecoverySystem.IsOut(p), $"a light block keeps the guard {steady}, a heavy one costs it");

        // ------------------------------------------------------------------ a bind
        foreach (var e in new[] { p, foe })
        {
            var held = new WeaponView(e).Held;
            if (held == Entity.Null) Sys<WeaponGripSystem>().Give(e, "Sword");
        }
        var bounce = new SurfacesMetEvent(foe, false, true, false, true, p.Get<BindComponent>().WeaponBounceSpeed * 1.01f);
        EventBus.Raise(p, ref bounce);
        Report.Check("bind.bounces", !bounce.Bound && !BindSystem.IsBound(p), $"parting at {bounce.Separation:0.00} m/s, they bounce");
        // Whatever speed they meet at, they bind.
        p.Get<BindComponent>().WeaponBounceSpeed = foe.Get<BindComponent>().WeaponBounceSpeed = 100f;
        BindPair pair = null;
        int blow = 0;
        void Heal() { BalanceScenarios.Heal(p); BalanceScenarios.Heal(foe); }
        // A blow into the guard, until one binds. A bind can slip (off a tip, say), so whoever needs one asks for it again.
        IEnumerator Bind()
        {
            if (BindSystem.IsBound(p)) yield break;
            grips.Break(p, foe);
            Act(p).Intent = Act(foe).Intent = default;
            gap = 1.7f;
            for (int go = 0; go < 10 && !BindSystem.IsBound(p); go++)
            {
                Act(p).AutoDefend = true;
                Heal();
                for (var w = Until(() => false, 0.7f); w.MoveNext();) yield return null;
                Act(foe).Random = new SharedRandom(1433); // dice the foe loses (ParryScenarios), so the guard meets the blow
                blow++;
                Act(foe).Intent.Attack = true;
                for (float t = 0; t < 1.5f && !BindSystem.IsBound(p); t += Dt) { Hold(); Act(p).Intent.Block = true; yield return null; }
                if (!BindSystem.IsBound(p))
                    Report.Info($"blow {blow} did not bind: parries {combat.ParryCount}, player {Act(p).State} able {CloseQuarters.Able(p)} right hand free {Free(p, AttackLimb.HandR)} cooldown {p.Get<BindComponent>().CooldownLeft:0.0}, foe {Act(foe).State} able {CloseQuarters.Able(foe)} right hand free {Free(foe, AttackLimb.HandR)}, grips {grips.Grips.Count}, holding {new WeaponView(p).Held != Entity.Null}/{new WeaponView(foe).Held != Entity.Null}, won {Act(foe).StrikeLands}");
            }
            Act(p).Intent.Block = false;
            pair = binds.Pairs.FirstOrDefault();
        }
        for (var b = Bind(); b.MoveNext();) yield return null;
        var last = combat.LastParry;
        Report.Info($"met at {combat.LastBlockSpeeds.In:0.0} m/s, quality {last.Quality:0.00}: would part at {combat.LastBlockSpeeds.In * last.Quality * ParrySystem.Config(foe).ParryRestitution:0.00} m/s");
        bool bound = BindSystem.IsBound(p) && BindSystem.IsBound(foe) && p.Get<BindComponent>().Opponent == foe;
        Report.Check("bind.starts", bound && p.Get<BindComponent>().Armed && foe.Get<BindComponent>().Armed && combat.WeaponOnLine(foe, false),
            $"parries {combat.ParryCount}, bound {bound}, no recoil {combat.WeaponOnLine(foe, false)}");
        if (!bound) yield break;
        float worst = 0f, jump = 0f, slid = 0f, kept = 0f;
        var gaps = new System.Text.StringBuilder();
        // Nobody wins it meanwhile.
        void Even() { p.Get<BindComponent>().Control = foe.Get<BindComponent>().Control = 0f; pair.RollLeft = 1f; pair.Time = 0f; }
        for (int go = 0; go < 4 && !(kept > 0.8f && worst < 0.06f); go++)
        {
            for (var b = Bind(); b.MoveNext();) yield return null;
            worst = slid = kept = 0f;
            gaps.Append("| ");
            float fraction = p.Get<BindComponent>().Fraction;
            for (float t = 0; t < 0.9f && BindSystem.IsBound(p); t += Dt)
            {
                Even(); Hold();
                float step = MathF.Max(1e-3f, MathF.Min(Dt, 0.05f)); // the frame about to run
                yield return null;
                if (!BindSystem.IsBound(p)) break;
                kept = t;
                float now = p.Get<BindComponent>().Fraction, length = Length(p);
                jump = MathF.Max(jump, MathF.Abs(now - fraction) * length / step);
                slid += MathF.Abs(now - fraction); fraction = now;
                gaps.Append($"{pair.Gap:0.000} ");
                if (t > 0.3f) worst = MathF.Max(worst, MathF.Abs(pair.Gap));
            }
        }
        Report.Info($"gap: {gaps}");
        Report.Check("bind.contact", kept > 0.8f && worst < 0.06f && jump <= p.Get<BindComponent>().SlideSpeed * 1.1f,
            $"bound for {kept:0.00} s, {worst:0.000} m apart at most once settled, contact slid {slid:0.00} of the blade at up to {jump:0.0} m/s");
        Report.Check("bind.limbs", !Free(p, AttackLimb.HandR) && Free(p, AttackLimb.HandL) && Free(p, AttackLimb.FootR) && Free(p, AttackLimb.KneeL),
            $"right hand free {Free(p, AttackLimb.HandR)}, left hand {Free(p, AttackLimb.HandL)}, foot {Free(p, AttackLimb.FootR)}");

        IEnumerator Strike(Entity who, Action each, Action<string, AttackLimb> thrown)
        {
            Act(who).Intent.Attack = true; Act(who).Intent.Direction = MoveDirection.Neutral;
            for (float t = 0; t < 1f; t += Dt)
            {
                each(); Hold(); yield return null;
                if (Act(who).State is not (CombatActionState.Windup or CombatActionState.Active)) continue;
                var w = combat.CurrentWeapon(who);
                thrown(w.ID, CombatRules.PhysicalLimb(who, CombatRules.CurrentAttack(w, Act(who)).Limb));
                yield break;
            }
        }
        for (var b = Bind(); b.MoveNext();) yield return null;
        (string Weapon, AttackLimb Limb) threw = ("", AttackLimb.HandR);
        for (var s = Strike(p, Even, (w, l) => threw = (w, l)); s.MoveNext();) yield return null;
        Report.Check("bind.free-strike", threw.Weapon == "Fists" && threw.Limb != AttackLimb.HandR && BindSystem.IsBound(p), $"threw {threw.Weapon} {threw.Limb}, still bound {BindSystem.IsBound(p)}");

        // ------------------------------------------------------------------ out of guard, bound and grabbing at once
        bool together = false;
        var closing = new System.Text.StringBuilder();
        for (int go = 0; go < 4 && !together; go++)
        {
            for (var b = Bind(); b.MoveNext();) yield return null;
            Lose(p, OutOfGuardCause.MissedStrike);
            closing.Append("| ");
            for (float t = 0; t < 5f && !together && BindSystem.IsBound(p); t += Dt)
            {
                gap = MathF.Max(0.8f, gap - Dt * 0.6f); // walks in on the bind
                Even(); Hold();
                if (gap < 0.9f && !p.Has<GrabReachComponent>() && !grips.GripsOf(p).Any() && Act(p).State == CombatActionState.Idle) { Act(p).Intent.Direction = MoveDirection.Neutral; Act(p).Intent.Grab = true; }
                yield return null;
                closing.Append($"{gap:0.00}:{pair.Gap:0.00}/{p.Get<BindComponent>().Fraction:0.0}/{foe.Get<BindComponent>().Fraction:0.0} ");
                together = BindSystem.IsBound(p) && GuardRecoverySystem.IsOut(p) && grips.GripsOf(p).Any();
            }
        }
        Report.Info($"walking in (distance:gap/contact): {closing}");
        Report.Check("all.together", together, $"bound {BindSystem.IsBound(p)}, out of guard {GuardRecoverySystem.IsOut(p)}, holding {grips.GripsOf(p).FirstOrDefault()?.Socket.Name ?? "nothing"}, last grab {clinch.LastGrab?.Socket} by {clinch.LastGrab?.Margin}");
        grips.Break(p, foe);

        for (int go = 0; go < 4 && binds.LastEnd is not { How: BindEnd.Pushed }; go++)
        {
            for (var b = Bind(); b.MoveNext();) yield return null;
            for (float t = 0; t < 4f && BindSystem.IsBound(p); t += Dt)
            {
                Hold();
                pair.Time = 0f;
                p.Get<BindComponent>().Control = 0.95f; foe.Get<BindComponent>().Control = -0.95f;
                Act(p).Intent.Attack = true; Act(p).Intent.Direction = MoveDirection.Forward;
                yield return null;
            }
        }
        var end = binds.LastEnd;
        Report.Check("bind.won", end is { How: BindEnd.Pushed } && end.Value.Winner == p && GuardRecoverySystem.IsOut(foe) && Act(p).CounterWindow > 0f,
            $"ended {end?.How}, won by the player {end?.Winner == p}, foe out of guard {GuardRecoverySystem.IsOut(foe)}, opening {Act(p).CounterWindow:0.00} s");

        gap = 0.8f;
        // ------------------------------------------------------------------ a grapple
        Act(p).Intent = Act(foe).Intent = default;
        Act(p).AutoDefend = Act(foe).AutoDefend = false;
        Heal();
        for (var w = Until(() => false, 1.2f); w.MoveNext();) yield return null;
        Heal();
        grips.Break(p, foe);
        int freeBefore = Sys<HandsSystem>().FreeHands(p);
        Report.Info($"before the grab: grips {grips.Grips.Count}, player able {CloseQuarters.Able(p)} {Act(p).State}, foe able {CloseQuarters.Able(foe)} {Act(foe).State}, bound {BindSystem.IsBound(p)}");
        IEnumerator Grab()
        {
            for (float t = 0; t < 10f && !grips.GripsOf(p).Any(); t += Dt)
            {
                Hold();
                if (!p.Has<GrabReachComponent>()) Act(p).Intent.Grab = true;
                yield return null;
            }
        }
        for (var g = Grab(); g.MoveNext();) yield return null;
        var grip = grips.GripsOf(p).FirstOrDefault();
        Report.Check("grab.wrist", grip is { Socket.Name: "WristR", LeftHand: true } && HandsSystem.Holding(grip.Hand) && Sys<HandsSystem>().FreeHands(p) == freeBefore - 1 && ClinchSystem.InClinch(foe),
            $"holds {grip?.Socket.Name ?? "nothing"} (last grab {clinch.LastGrab?.Socket} by {clinch.LastGrab?.Margin}), left hand {grip?.LeftHand}, foe in the clinch {ClinchSystem.InClinch(foe)}, free hands {freeBefore} to {Sys<HandsSystem>().FreeHands(p)}");
        if (grip == null) yield break;
        Report.Check("grab.limbs", !Free(foe, AttackLimb.HandR) && Free(foe, AttackLimb.HandL) && Free(foe, AttackLimb.FootR) && Free(foe, AttackLimb.KneeR) && !Free(p, AttackLimb.HandL) && Free(p, AttackLimb.HandR),
            $"foe free: right hand {Free(foe, AttackLimb.HandR)}, left {Free(foe, AttackLimb.HandL)}, foot {Free(foe, AttackLimb.FootR)}, knee {Free(foe, AttackLimb.KneeR)}; player free: left hand {Free(p, AttackLimb.HandL)}, right {Free(p, AttackLimb.HandR)}");
        threw = ("", AttackLimb.HandR);
        for (var s = Strike(foe, () => { }, (w, l) => threw = (w, l)); s.MoveNext();) yield return null;
        Report.Check("grab.free-strike", threw.Weapon == "Fists" && threw.Limb != AttackLimb.HandR, $"the foe threw {threw.Weapon} {threw.Limb}");
        Heal();
        for (var g = Grab(); g.MoveNext();) yield return null;
        bool heldAgain = grips.GripsOn(foe).Any();
        for (float t = 0; t < 10f && grips.GripsOn(foe).Any(); t += Dt)
        {
            Hold();
            Act(foe).Intent.Direction = MoveDirection.Back; Act(foe).Intent.Grab = true;
            yield return null;
        }
        Report.Info($"held again {heldAgain}, grips {grips.Grips.Count}, player free hands {Sys<HandsSystem>().FreeHands(p)} of {freeBefore}, foe right hand free {Free(foe, AttackLimb.HandR)}");
        Report.Check("grab.break-free", heldAgain && !grips.GripsOn(foe).Any() && Sys<HandsSystem>().FreeHands(p) == freeBefore && Free(foe, AttackLimb.HandR), "tore loose, and the hand is free again");
    }

    static float Length(Entity e) => Sys<BladeGeometrySystem>().TryBladeSegment(e, out var grip, out var tip, out _, out _) ? (float)(tip - grip).Length : 0f;
}
