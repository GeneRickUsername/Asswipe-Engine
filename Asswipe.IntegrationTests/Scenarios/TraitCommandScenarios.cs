using System.Collections;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>The skill, talent and attribute commands typed in the console (see <see cref="TraitCommandTests"/>).</summary>
[Scenario("trait-commands", Small = true)]
public static class TraitCommandScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 10; i++) yield return null;

        var console = ScenarioApp.Sys<DevConsoleSystem>();
        var player = sp.PlayerEntity;
        int strength = player.Get<AttributesComponent>().Strength;
        foreach (string line in new[] { "skill me medicine 40", "skill me Medicine +5", "talent me poison resist 3", "attribute me strength 50", "attr me strength -20", "skill me", "talent me", "attribute me" })
            console.Execute(line);
        yield return null;
        int medicine = player.Has<SkillsComponent>() ? player.Get<SkillsComponent>().MasteryOf("Medicine") : 0;
        int resist = player.Has<TalentsComponent>() ? player.Get<TalentsComponent>().BonusFor("PoisonResist") : 0;
        int now = player.Get<AttributesComponent>().Strength;
        Report.Check("trait.skill", medicine == 45, $"Medicine {medicine}");
        Report.Check("trait.talent", resist == 3, $"PoisonResist {resist}");
        Report.Check("trait.attribute", now == strength + 30, $"Strength {strength} to {now}");
    }
}
