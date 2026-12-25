using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Skills;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Components.UI;
using Silk.NET.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Opens the character panel with its key, points at an entry, and closes it again.</summary>
[Scenario("panel")]
public static class PanelScenarios
{
    static List<Entity> Named(string name)
    {
        var found = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<WidgetComponent, WidgetTextComponent>(), (Entity e) => { if (e.Get<WidgetComponent>().Name == name) found.Add(e); });
        return found;
    }

    static List<string> Shown(string name) => Named(name).Select(e => e.Get<WidgetTextComponent>().Text).ToList();

    static IEnumerable Press(Key key)
    {
        Input.InjectKey(key, true);
        yield return null;
        yield return null;
        Input.InjectKey(key, false);
        yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var player = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent>(), (Entity e) => { if (e.Get<CombatMovementComponent>().PlayerControlled) player = e; });
        var panel = ScenarioApp.Sys<CharacterPanelSystem>();
        Report.Check("load", playing && player != Entity.Null && !panel.IsOpen, sp.LastError ?? "");
        if (player == Entity.Null) yield break;

        foreach (var _ in Press(Key.U)) yield return null;
        var names = Shown("Name");
        string[] sections = ["Attributes", "Skills", "Talents", "Proficiencies", "Specializations"];
        Report.Check("open", panel.IsOpen && sections.All(names.Contains) && names.Contains("Strength") && names.Contains("None yet"), string.Join(", ", names));

        // It follows the numbers, and works without the component having been there.
        var talents = new TalentsComponent();
        talents.Talents["PoisonResist"] = 3;
        player.Add(talents);
        yield return null;
        yield return null;
        var entry = Named("Name").FirstOrDefault(e => e.Get<WidgetTextComponent>().Text == "Poison resist");
        Report.Check("follows", entry.IsAlive(), string.Join(", ", Shown("Name")));

        if (entry.IsAlive())
        {
            var rect = entry.Get<WidgetRectComponent>();
            Input.InjectKey(Key.AltLeft, true);
            for (int i = 0; i < 3; i++) yield return null;
            Input.InjectCursor(rect.ComputedPosition + rect.ComputedSize * 0.5f);
            for (int i = 0; i < 3; i++) yield return null;
            Report.Check("explains", Shown("Explained").Any(t => t.Contains("+3")) && Input.IsMouseCapturedByUi, $"{string.Join(", ", Shown("Explained"))}; the panel has the mouse: {Input.IsMouseCapturedByUi}");
            Input.InjectKey(Key.AltLeft, false);
            for (int i = 0; i < 3; i++) yield return null;
        }

        var cursor = Input.CursorMode;
        foreach (var _ in Press(Key.Escape)) yield return null;
        bool escaped = !panel.IsOpen;
        foreach (var _ in Press(Key.U)) yield return null;
        bool again = panel.IsOpen;
        foreach (var _ in Press(Key.U)) yield return null;
        Report.Check("close", escaped && again && !panel.IsOpen && Input.CursorMode == cursor && Named("Explained").Count == 0, $"Escape {escaped}, U opens {again}, U closes {!panel.IsOpen}, cursor {cursor} to {Input.CursorMode}");
    }
}
