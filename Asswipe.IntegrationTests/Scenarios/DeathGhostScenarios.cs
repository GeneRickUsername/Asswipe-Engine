using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>A player who dies becomes a ghost, as if by the ghost command, until they respawn (see <see cref="DeathGhostTests"/>).</summary>
[Scenario("death-ghost", Small = true)]
public static class DeathGhostScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Entity Ghost() => AdminGhostSystem.FindGhost(ScenarioApp.C.World);
    static bool Dead(Entity e) => e.Has<DeadComponent>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 10; i++) yield return null;

        var p = Player;
        Entity Ghost() => AdminGhostSystem.FindGhost(ScenarioApp.C.World);
        Report.Check("ghost.off-while-alive", Ghost() == Entity.Null, "the player is alive");
        Sys<BodySystem>().Kill(p, "test");
        for (int i = 0; i < 6; i++) yield return null;
        var ghost = Ghost();
        Report.Check("ghost.on-when-dead", ghost != Entity.Null && !ghost.Has<AdminGhostComponent>() && ghost.Get<CameraComponent>().IsActive, "a plain ghost, looked through");
        Report.Check("ghost.leaves-the-body", p.IsAlive() && Dead(p) && !p.Get<CombatMovementComponent>().PlayerControlled, "the corpse stays, unsteered");
        BalanceScenarios.Heal(p);
        for (int i = 0; i < 6; i++) yield return null;
        Report.Check("ghost.stays-after-revive", Ghost() == ghost && !Dead(p), "healing the body does not pull the player back in");
        Sys<DevConsoleSystem>().Execute("respawn");
        for (int i = 0; i < 6; i++) yield return null;
        Report.Check("ghost.off-after-respawn", Ghost() == Entity.Null && Player != p && Player.Get<CombatMovementComponent>().PlayerControlled && !Dead(Player), "a new body, no ghost");
    }
}
