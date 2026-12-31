using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The attack button in the Arena, on the real mouse input, an opponent just out of reach: let go early it feints, held it strikes and
/// goes on striking, and a press that came from no button always goes through (see <see cref="HoldToStrikeTests"/>).
/// </summary>
[Scenario("hold-to-strike", Small = true)]
public static class HoldToStrikeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static float Dt => ScenarioApp.LastDelta;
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
        Sys<AiSystem>().Active = false;
        Sys<WeaponGripSystem>().Give(p, "Sword");
        var others = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>(), (Entity e) => { if (e != p) others.Add(e); });
        var spot = p.Get<TransformComponent>().Position.ToFloat();
        void Place()
        {
            BalanceScenarios.Place(p, spot, 0f);
            for (int i = 0; i < others.Count; i++) if (others[i].IsAlive()) BalanceScenarios.Place(others[i], spot + new Vector3(3f * i, 0f, i == 0 ? 3.5f : 40f), MathF.PI);
        }
        void Button(bool down) => Input.InjectMouseButton(MouseButton.Left, down);

        var bones = SkeletonHierarchy.BoneMap(p);
        Vector3 Hand() => (SkeletonHierarchy.ComputeWorldMatrix(bones["hand.R"]).GetTranslation() - p.Get<TransformComponent>().Position).ToFloat();
        // What the fighter did since the last Watch: strikes started, feints, whether the guard was touched between, and the hand's fastest.
        int strikes = 0, feints = 0, missed = 0, guards = 0;
        float speed = 0f, reach = 0f, away = 0f;
        var rest = Vector3.Zero;
        var last = Vector3.Zero;
        var moves = new List<string>();
        void Watch() { strikes = feints = missed = guards = 0; speed = reach = away = 0f; moves.Clear(); }
        IEnumerator For(float time, Func<bool> done = null)
        {
            for (float t = 0; t < time && done?.Invoke() != true; t += Dt)
            {
                var before = Act(p);
                Place();
                yield return null;
                var now = Act(p);
                var hand = Hand();
                if (last != Vector3.Zero) speed = MathF.Max(speed, (hand - last).Length() / Dt);
                last = hand;
                away = MathF.Max(away, (hand - rest).Length());
                bool began = now.State == CombatActionState.Active && (before.State != CombatActionState.Active || now.PoseTo != before.PoseTo);
                if (began)
                {
                    strikes++;
                    moves.Add(Sys<CombatActionSystem>().CurrentWeapon(p).PoseGraph[now.PoseTo].Name);
                    if (CombatRules.Node(Sys<CombatActionSystem>().CurrentWeapon(p), now.PoseFrom) is { Stage: PoseStage.Guard }) guards++;
                }
                if (now.Feinting && !before.Feinting) { feints++; reach = now.FeintReach; }
                if (GuardRecoverySystem.IsOut(p)) missed = 1;
            }
        }
        for (var w = For(1f); w.MoveNext();) yield return null;
        rest = Hand();

        // The whole strike, held to its end, then let go.
        Watch();
        Button(true);
        for (var w = For(1.5f, () => Act(p).State == CombatActionState.Recovery); w.MoveNext();) yield return null;
        Button(false);
        for (var w = For(1.5f); w.MoveNext();) yield return null;
        float fullOut = away;
        Report.Check("hold.strikes", strikes == 1 && feints == 0 && missed == 1 && Act(p).State == CombatActionState.Idle,
            $"held to the end: {strikes} strike(s), {feints} feint(s), out of guard {missed == 1}, hand out {away:0.00} m at up to {speed:0.0} m/s");

        // Let go halfway out.
        for (var w = For(2f, () => !GuardRecoverySystem.IsOut(p)); w.MoveNext();) yield return null;
        Watch();
        Button(true);
        for (var w = For(1.5f, () => Act(p).State == CombatActionState.Active && Act(p).StateTime > 0.35f * Act(p).StateLength); w.MoveNext();) yield return null;
        Button(false);
        speed = 0f; // only the way back: the way out starts from the relaxed stance
        float back = 0f;
        for (var w = For(1f, () => Act(p).State == CombatActionState.Idle); w.MoveNext();) { back += Dt; yield return null; }
        for (var w = For(0.4f); w.MoveNext();) yield return null;
        Report.Check("release.feints", feints == 1 && missed == 0 && Act(p).State == CombatActionState.Idle && back < 0.4f,
            $"let go early: {feints} feint(s) from {reach:0.00} of the way out, back in guard after {back:0.00} s, out of guard {missed == 1}");
        Report.Check("release.smooth", speed <= 15f && away < fullOut && (Hand() - rest).Length() < 0.1f,
            $"hand out {away:0.00} m of {fullOut:0.00}, back at up to {speed:0.0} m/s, ends {(Hand() - rest).Length():0.00} m from the guard");

        // Kept down.
        Watch();
        Button(true);
        for (var w = For(15f, () => guards >= 3); w.MoveNext();) yield return null;
        Button(false);
        Report.Check("hold.repeats", guards >= 3 && strikes > guards && feints == 0, $"kept down: {string.Join(", ", moves)}; {guards} of {strikes} straight from the guard");
        for (var w = For(1.5f); w.MoveNext();) yield return null;
        int after = strikes;
        for (var w = For(1f); w.MoveNext();) yield return null;
        Report.Check("release.stops", strikes == after && Act(p).State == CombatActionState.Idle, "let go: no more strikes");

        // A press from no button (AI, console).
        Watch();
        Act(p).Intent.Attack = true;
        for (var w = For(1.5f); w.MoveNext();) yield return null;
        Report.Check("press.commits", strikes == 1 && feints == 0, $"a press without a button: {strikes} strike(s), {feints} feint(s)");
    }
}
