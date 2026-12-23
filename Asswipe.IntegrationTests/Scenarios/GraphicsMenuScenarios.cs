using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Shared.Components.UI;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Goes from the options menu to Options > Graphics and presses every switch there.</summary>
public static class GraphicsMenuScenarios
{
    public static IEnumerator Run()
    {
        string before = GraphicsSettings.FilePath;
        GraphicsSettings.FilePath = Path.Combine(Path.GetTempPath(), $"asswipe-graphics-{Guid.NewGuid():N}.yml");
        IEnumerable Wait(int frames) { for (int i = 0; i < frames; i++) yield return null; }
        foreach (var _ in Wait(5)) yield return null;

        var (screens, settings) = (ScenarioApp.Sys<UiScreenSystem>(), ScenarioApp.Sys<GraphicsSettingsSystem>());
        void Click(string action)
        {
            var found = Entity.Null;
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<WidgetClickActionComponent>(), (Entity e, ref WidgetClickActionComponent c) => { if (c.Action == action) found = e; });
            if (found == Entity.Null) return;
            var ev = new WidgetClickedEvent(found, action);
            EventBus.Send(ref ev);
        }
        string Shown(string id)
        {
            string text = "missing";
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<WidgetClickActionComponent, WidgetTextComponent>(), (ref WidgetClickActionComponent c, ref WidgetTextComponent t) => { if (c.Action == "graphics:" + id) text = t.Text; });
            return text;
        }

        screens.Show(SinglePlayerSystem.OptionsScreenId);
        foreach (var _ in Wait(3)) yield return null;
        Click("screen:" + GraphicsMenuSystem.ScreenId);
        foreach (var _ in Wait(3)) yield return null;
        Report.Check("opens", screens.CurrentScreen == GraphicsMenuSystem.ScreenId, $"showing {screens.CurrentScreen}");

        string Labels() => string.Join(", ", GraphicsSettings.Effects.Select(e => $"{e.Id} {Shown(e.Id)}"));
        bool allOn = GraphicsSettings.Effects.All(e => Shown(e.Id) == "On" && e.Get(settings.Current)) && Shown("quality") == "Medium";
        string first = Labels();
        foreach (var effect in GraphicsSettings.Effects) Click("graphics:" + effect.Id);
        Click("graphics:quality");
        foreach (var _ in Wait(3)) yield return null;
        bool allOff = GraphicsSettings.Effects.All(e => Shown(e.Id) == "Off" && !e.Get(settings.Current)) && Shown("quality") == "Low";
        Report.Check("switches", allOn && allOff, $"at first {first}; pressed {Labels()}, {Shown("quality")}");

        var saved = GraphicsSettings.Load(_ => { });
        Report.Check("saved", saved.Quality == GraphicsQuality.Low && GraphicsSettings.Effects.All(e => !e.Get(saved)));

        File.Delete(GraphicsSettings.FilePath);
        GraphicsSettings.FilePath = before;
    }
}
