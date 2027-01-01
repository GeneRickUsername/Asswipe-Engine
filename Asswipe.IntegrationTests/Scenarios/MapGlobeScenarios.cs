using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Maps;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using Input = Asswipe.Client.Engine.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>The Map Editor's view over a planet: to the ground and back with the mouse, the list of places, and towns that move.</summary>
[Scenario("map-globe", Small = true)]
public static class MapGlobeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    /// <summary>Waits until the view has got where it flies to.</summary>
    static IEnumerable Landed(MapEditorSystem ed)
    {
        for (int i = 0; i < 300 && (i < 3 || ed.GlobeView.Flying); i++) yield return null;
    }

    public static IEnumerator Run()
    {
        foreach (var _ in Frames(5)) yield return null;
        var graphics = Sys<GraphicsSettingsSystem>().Current;
        graphics.Quality = GraphicsQuality.Low;
        foreach (var effect in GraphicsSettings.Effects) effect.Set(graphics, false);
        IoCManager.Resolve<AtmospherePass>().Quality = SkyQuality.Off;

        var (ed, proto) = (Sys<MapEditorSystem>(), Sys<PrototypeManager>());
        Sys<UiScreenSystem>().Show(MapEditorSystem.ScreenId);
        foreach (var _ in Frames(3)) yield return null;
        ed.LoadFile("Solar");
        foreach (var _ in Frames(30)) yield return null;
        var (view, globe) = (ed.View, ed.GlobeView);
        var screen = new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        Vector2 middle = screen * 0.5f, aside = screen * new Vector2(0.62f, 0.4f);
        double Over() => Height(ed.EyePosition);
        double Height(Vector3D<double> at) => (at - globe.Globe.Middle).Length - globe.Globe.Radius - globe.Globe.Top(globe.Globe.Way(at));
        double Apart(Vector3D<double> a, Vector3D<double> b) => (a - b).Length;
        var start = ed.Document.Entities.First(e => proto.Has<SpawnPointComponent>(e) && proto.Get<SpawnPointComponent>(e).Kind == SpawnKind.Player);
        Report.Check("arrive", globe.Over && globe.Globe.Ground != null && Apart(view.Focus, ed.PositionOf(start.Uid).ToDouble()) < 1.0, $"{Apart(view.Focus, ed.PositionOf(start.Uid).ToDouble()):0.#} m from where players start");

        // All of the planet, and down to the ground under the mouse.
        ed.Handle("map:view-planet");
        foreach (var _ in Landed(ed)) yield return null;
        double far = Over();
        bool named = ed.Names.Shown.Any(n => n.StartsWith("town1", StringComparison.Ordinal));
        string names = string.Join(" | ", ed.Names.Shown);
        Report.Check("planet", far > globe.Globe.Radius && far < 3 * globe.Globe.Radius && named, $"{far / 1000:0} km up, {names}");
        bool aimed = globe.TryUnder(aside, out var target);
        double lowest = double.MaxValue, most = 0;
        for (int i = 0; i < 100; i++)
        {
            globe.Zoom(1f, aside);
            yield return null;
            lowest = Math.Min(lowest, Over());
            if (EditorViewport.TryProject(target, out var at)) most = Math.Max(most, Vector2.Distance(at, aside));
        }
        Report.Check("zoom", aimed && lowest > 0.2 && Over() < 20 && Apart(ed.EyePosition, target) < 20 && most < 12, $"{Apart(ed.EyePosition, target):0.0} m from it, never lower than {lowest:0.00} m, it slipped {most:0.0} px at most");
        for (int i = 0; i < 100; i++) globe.Zoom(-1f, aside);
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("zoom.out", Over() > globe.Globe.Radius && view.TopDown > 0.99f, $"{Over() / 1000:0} km up");

        // Dragged from the middle, the ground stays under the mouse. Both with the real mouse.
        ed.GoTo(-39.07, -87.62);
        foreach (var _ in Landed(ed)) yield return null;
        view.Distance = 4000f;
        foreach (var _ in Frames(3)) yield return null;
        ed.Select(0);
        Input.InjectCursor(middle);
        foreach (var _ in Frames(2)) yield return null;
        bool on = globe.TryUnder(middle, out var grabbed);
        Input.InjectMouseButton(MouseButton.Left, true);
        foreach (var _ in Frames(2)) yield return null;
        bool holding = globe.Holding;
        for (int i = 1; i <= 5; i++) { Input.InjectCursor(Vector2.Lerp(middle, aside, i / 5f)); yield return null; }
        foreach (var _ in Frames(2)) yield return null;
        EditorViewport.TryProject(grabbed, out var went);
        Input.InjectMouseButton(MouseButton.Left, false);
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("drag", on && holding && !globe.Holding && Vector2.Distance(went, aside) < 3f, $"{Vector2.Distance(went, aside):0.0} px off, holding {holding}");

        // Along the ground for a third of the way round, it stays as high, and up stays up.
        double high = Over();
        var from = view.Focus;
        double low = double.MaxValue;
        for (int i = 0; i < 60; i++)
        {
            globe.Go(2000f, 0f, 0f);
            yield return null;
            low = Math.Min(low, Over());
        }
        var up = Vector3.Transform(Vector3.UnitY, view.Upright);
        float stands = Vector3.Dot(up, Vector3.Normalize((view.Focus - globe.Globe.Middle).ToFloat()));
        Report.Check("fly", low > 300 && Math.Abs(Over() - high) < 2000 && stands > 0.9999f && Apart(from, view.Focus) > 90_000, $"from {high:0} m up to {Over():0} m, {low:0} m at the lowest, {Apart(from, view.Focus) / 1000:0} km away");
        globe.North();
        foreach (var _ in Landed(ed)) yield return null;
        Report.Check("north", MathF.Abs(MathF.IEEERemainder(view.Yaw, MathF.Tau)) < 1e-3f);

        // The list of places, a typed place, and back again.
        var town = ed.Document.Entities.First(e => proto.Has<SettlementComponent>(e));
        var places = new MapPlaces(ed);
        var listed = places.List();
        places.Pick(listed.ToList().FindIndex(n => n.StartsWith("town1", StringComparison.Ordinal)));
        foreach (var _ in Landed(ed)) yield return null;
        bool there = ed.SelectedUid == town.Uid && Apart(view.Focus, ed.PositionOf(town.Uid).ToDouble()) < 1.0;
        places.Typed("12.5, 40.25");
        foreach (var _ in Landed(ed)) yield return null;
        var (latitude, longitude) = globe.Globe.Coordinates(view.Focus);
        bool typed = Math.Abs(latitude - 12.5) < 1e-4 && Math.Abs(longitude - 40.25) < 1e-4 && Over() > 1;
        places.Typed("nowhere");
        bool told = ed.StatusText.Contains("nowhere");
        ed.Handle("map:back");
        foreach (var _ in Landed(ed)) yield return null;
        Report.Check("places", there && typed && told && Apart(view.Focus, ed.PositionOf(town.Uid).ToDouble()) < 1.0, $"{listed.Count} places, town {there}, typed {latitude:0.###} {longitude:0.###}, told {told}");
        Input.InjectCursor(aside);
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("readout", ed.Names.Readout.StartsWith("Home", StringComparison.Ordinal) && (ed.Names.Readout.Contains("slope") || ed.Names.Readout.Contains("water")), ed.Names.Readout);

        // A town goes as one piece, and comes back with one undo.
        SettlementComponent Town() => proto.Get<SettlementComponent>(ed.Document.Find(town.Uid)!);
        double Span() => Apart(SettlementPlacement.Direction(Town().Nodes[1].Latitude, Town().Nodes[1].Longitude), SettlementPlacement.Direction(Town().Nodes[2].Latitude, Town().Nodes[2].Longitude)) * globe.Globe.Radius;
        double wide = Span(), was = Town().Nodes[0].Latitude;
        var before = ed.PositionOf(town.Uid);
        ed.SetPosition(town.Uid, before + Vector3.Transform(new Vector3(0, 0, -300), view.Upright));
        float moved = Vector3.Distance(before, ed.PositionOf(town.Uid));
        bool north = Town().Nodes[0].Latitude > was;
        ed.SetProperty("Seed", Town().Seed.ToString());
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("town.move", MathF.Abs(moved - 300f) < 40f && north && Math.Abs(Span() - wide) < 0.05 && ed.Unsaved, $"{moved:0} m, {wide:0.00} m wide and then {Span():0.00} m");
        ed.Handle("map:undo");
        bool first = Math.Abs(Town().Nodes[0].Latitude - was) < 1e-9 || Vector3.Distance(before, ed.PositionOf(town.Uid)) < 0.01f;
        Report.Check("town.undo", first, $"{Vector3.Distance(before, ed.PositionOf(town.Uid)):0.00} m from where it was");

        ed.Handle("map:close");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("close", Sys<UiScreenSystem>().CurrentScreen == "EditorSelector");
    }
}
