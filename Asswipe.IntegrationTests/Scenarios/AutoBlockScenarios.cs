using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Automatic blocking in the Arena against blows of the combat styles (no combat graphs): an opponent in reach throws a
/// punches, kicks and sword cuts at a fighter who presses nothing (see <see cref="AutoBlockTests"/>).
/// </summary>
[Scenario("auto-block", Small = true)]
public static class AutoBlockScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static ref CombatActionComponent Act(in Entity e) => ref e.Get<CombatActionComponent>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 40; i++) yield return null;

        var p = sp.PlayerEntity;
        Entity foe = Entity.Null;
        string fists = NaturalWeaponsComponent.UnarmedOf(p).Id ?? "";
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) =>
        {
            if (foe == Entity.Null && e != p && !e.Get<AiComponent>().DrawOnly && NaturalWeaponsComponent.UnarmedOf(e).Id == fists) foe = e;
        });
        Report.Check("foe", foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        Sys<AiSystem>().Active = false;
        foe.Remove<AiComponent>();

        var combat = Sys<CombatActionSystem>();
        var spot = p.Get<TransformComponent>().Position.ToFloat();
        float gap = 0.95f;
        void Place()
        {
            BalanceScenarios.Place(p, spot, MathF.PI / 2f);
            BalanceScenarios.Place(foe, spot + Vector3.UnitX * gap, -MathF.PI / 2f);
        }

        // One blow from rest: what the defender did about it.
        var met = AutoDefense.None;
        var thrown = CombatTechniqueKind.None;
        float raised = 0f;
        int parries = 0;
        IEnumerator Blow(MoveDirection direction, bool heavy)
        {
            BalanceScenarios.Heal(p); BalanceScenarios.Heal(foe);
            for (float t = 0f; t < 1f || (t < 6f && (!combat.CanStrike(foe) || !combat.CanStrike(p) || Act(foe).State != CombatActionState.Idle || Act(p).Defense != AutoDefense.None)); t += ScenarioApp.LastDelta)
            { Place(); yield return null; }
            met = AutoDefense.None; thrown = CombatTechniqueKind.None; raised = 0f;
            int before = combat.ParryCount;
            ref var intent = ref Act(foe).Intent;
            intent.Direction = direction;
            if (heavy) intent.Heavy = true; else intent.Attack = true;
            bool began = false;
            for (float t = 0f; t < 2f; t += ScenarioApp.LastDelta)
            {
                Place();
                yield return null;
                if (Act(foe).State is CombatActionState.Windup or CombatActionState.Active) { began = true; thrown = foe.Get<CombatStyleComponent>().ActiveTechnique; }
                if (Act(p).DefendWeight > raised) { raised = Act(p).DefendWeight; met = Act(p).Defense; }
                if (began && Act(foe).State == CombatActionState.Idle) break;
            }
            parries = combat.ParryCount - before;
        }
        string Said() => $"{thrown}: {met}, guard up to {raised:0.00}, parries {parries}; decision {combat.LastBlockDecision}, limb {combat.LastBlockLimb}";

        if (!foe.Has<CombatStyleComponent>()) foe.Add(new CombatStyleComponent());
        foe.Get<CombatStyleComponent>().UnarmedStyle = UnarmedSchool.Nameless;
        for (var b = Blow(MoveDirection.Any, heavy: false); b.MoveNext();) yield return null;
        Report.Check("punch.blocked", met == AutoDefense.Intercept && raised > 0.5f && parries > 0, Said());

        foe.Get<CombatStyleComponent>().UnarmedStyle = UnarmedSchool.BoxingMuayThai;
        foe.Get<CombatStyleComponent>().BoxingMuayThaiFamiliarity = 1f;
        for (var b = Blow(MoveDirection.Left, heavy: false); b.MoveNext();) yield return null;
        float hookSide = combat.LastBlockLimb.Side;
        Report.Check("hook.blocked", met == AutoDefense.Intercept && raised > 0.5f && parries > 0, Said());
        for (var b = Blow(MoveDirection.Forward, heavy: false); b.MoveNext();) yield return null;
        float crossSide = combat.LastBlockLimb.Side;
        Report.Check("side.follows-hand", hookSide == -crossSide, $"lead hook met on {hookSide}, cross on {crossSide} (+1 left)");
        for (var b = Blow(MoveDirection.Right, heavy: false); b.MoveNext();) yield return null;
        Report.Check("low-kick.checked", met == AutoDefense.Check && raised > 0.5f, Said());
        for (var b = Blow(MoveDirection.Left, heavy: true); b.MoveNext();) yield return null;
        Report.Check("high-kick.blocked", met == AutoDefense.Intercept && raised > 0.5f, Said());

        foreach (var e in new[] { p, foe }) Sys<WeaponGripSystem>().Give(e, "Sword");
        gap = 1.6f;
        for (var b = Blow(MoveDirection.Any, heavy: false); b.MoveNext();) yield return null;
        Report.Check("sword.blocked", met == AutoDefense.Intercept && raised > 0.5f && parries > 0, Said());
        // A rising cut comes in low: an armed fighter meets it with the sword, not with a shin.
        for (var b = Blow(MoveDirection.Back, heavy: false); b.MoveNext();) yield return null;
        Report.Check("sword-low.blocked", met == AutoDefense.Intercept && raised > 0.5f, Said());

        // The switch still turns it off.
        Act(p).AutoDefend = false;
        for (var b = Blow(MoveDirection.Any, heavy: false); b.MoveNext();) yield return null;
        Report.Check("switch.off", met == AutoDefense.None && raised == 0f, Said());
    }
}
