using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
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
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using Input = Asswipe.Client.Engine.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Building on a planet in the Map Editor: finding a site on the far side, placing within a metre, and moving things along the ground.</summary>
[Scenario("map-place", Small = true)]
public static class MapPlaceScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    static IEnumerable Landed(MapEditorSystem ed)
    {
        for (int i = 0; i < 300 && (i < 3 || ed.GlobeView.Flying); i++) yield return null;
    }

    static IEnumerable Click()
    {
        Input.InjectMouseButton(MouseButton.Left, true);
        yield return null;
        Input.InjectMouseButton(MouseButton.Left, false);
        yield return null;
    }

    static IEnumerable Drag(Vector2 from, Vector2 to)
    {
        Input.InjectCursor(from);
        foreach (var _ in Frames(2)) yield return null;
        Input.InjectMouseButton(MouseButton.Left, true);
        foreach (var _ in Frames(2)) yield return null;
        for (int i = 1; i <= 4; i++) { Input.InjectCursor(Vector2.Lerp(from, to, i / 4f)); yield return null; }
        foreach (var _ in Frames(2)) yield return null;
        Input.InjectMouseButton(MouseButton.Left, false);
        foreach (var _ in Frames(2)) yield return null;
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
        var (view, globe, work) = (ed.View, ed.GlobeView, ed.Work);
        var middle = new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f;
        double Apart(Vector3D<double> a, Vector3D<double> b) => (a - b).Length;

        // The site on the other side of the planet.
        var clock = Stopwatch.StartNew();
        var sites = ed.Sites.List();
        double took = clock.Elapsed.TotalMilliseconds;
        double Far(string s) => double.Parse(s.Split("deg, ")[1].Split(' ')[0], CultureInfo.InvariantCulture);
        int farthest = sites.Count == 0 ? -1 : Enumerable.Range(0, sites.Count).MaxBy(i => Far(sites[i]));
        ed.Sites.Pick(farthest);
        foreach (var _ in Landed(ed)) yield return null;
        foreach (var _ in Frames(3)) yield return null;
        var here = GroundSite.Of(globe.Globe.Ground!, globe.Globe.Way(view.PreciseFocus), ed.Sites.Wish.Size * 0.5);
        Report.Check("sites", farthest >= 0 && Far(sites[farthest]) > 90 && here.Wrong(ed.Sites.Wish.Steepest) == null, $"{sites.Count} in {took:0} ms, went to {(farthest < 0 ? "none" : sites[farthest])}");

        // From far away the first click flies there, the second one places.
        view.Distance = 20_000f;
        ed.Select(0);
        Input.InjectCursor(middle);
        foreach (var _ in Frames(3)) yield return null;
        ed.Handle("map:place-surface");
        foreach (var _ in Frames(2)) yield return null;
        globe.TryUnder(middle, out var chosen);
        int had = ed.Document.Entities.Count();
        foreach (var _ in Click()) yield return null;
        foreach (var _ in Landed(ed)) yield return null;
        bool none = ed.Document.Entities.Count() == had && ed.ActivePlaceTool == MapPlaceTool.SurfaceStamp;
        float near = view.Distance;
        EditorViewport.TryProject(chosen, out var seen);
        foreach (var _ in Click()) yield return null;
        foreach (var _ in Frames(3)) yield return null;
        var stamp = ed.Document.Find(ed.SelectedUid);
        bool put = stamp != null && proto.Has<LevelStampComponent>(stamp);
        var spec = put ? proto.Get<LevelStampComponent>(stamp!) : default;
        double off = put ? Apart(SettlementPlacement.Direction(spec.Latitude, spec.Longitude), globe.Globe.Way(chosen)) * globe.Globe.Radius : -1;
        Report.Check("place", none && put && off < 1.0 && ed.Document.Entities.Count() == had + 1 && near < 1000, $"first click {none}, {off:0.000} m from the spot, seen from {near:0} m, {Vector2.Distance(seen, middle):0.0} px from the mouse. {ed.StatusText}");

        // Nudged sideways it keeps its height.
        if (put)
        {
            var was = ed.PositionOf(stamp!.Uid);
            ed.Slide(stamp!, was + Vector3.Transform(new Vector3(40, 0, 0), view.Upright));
            var now = proto.Get<LevelStampComponent>(stamp!);
            Report.Check("slide", now.Height == spec.Height && now.Longitude > spec.Longitude && Math.Abs(now.Latitude - spec.Latitude) < 1e-4, $"{spec.Longitude} to {now.Longitude}, height {now.Height}");
        }

        // The patch to work on, and the grid on the ground.
        var place = work.From(new(30, -20), 2.0);
        var back = work.To(place);
        Report.Check("work", work.On && Math.Abs(back.X - 30) < 0.01 && Math.Abs(back.Y + 20) < 0.01 && Math.Abs(work.Over(place) - 2) < 0.01 && work.Step >= ed.Grid, $"{back}, lines {work.Step} m apart");

        // A thing on the ground is dragged along it.
        var ground = work.From(work.To(view.PreciseFocus) + new Vector2D<double>(0, 60));
        ed.GoTo(globe.Globe.Coordinates(ground).Latitude, globe.Globe.Coordinates(ground).Longitude);
        foreach (var _ in Landed(ed)) yield return null;
        ed.Handle("map:add-prop");
        foreach (var _ in Frames(5)) yield return null;
        int lamp = ed.SelectedUid;
        double over = work.Over(ed.PositionOf(lamp).ToDouble());
        var from = ed.PositionOf(lamp);
        ed.Slide(ed.Document.Find(lamp)!, from + Vector3.Transform(new Vector3(25, 0, 0), view.Upright));
        double after = work.Over(ed.PositionOf(lamp).ToDouble());
        Report.Check("ground", ed.SelectedKind == MapObjectKind.Prop && Math.Abs(after - over) < 0.1 && Vector3.Distance(from, ed.PositionOf(lamp)) > 20, $"{ed.SelectedKind} {over:0.00} m over the ground, then {after:0.00}, moved {Vector3.Distance(from, ed.PositionOf(lamp)):0.0} m");
        ed.Handle("map:focus");
        foreach (var _ in Landed(ed)) yield return null;
        ed.Select(0);
        foreach (var _ in Frames(2)) yield return null;
        from = ed.PositionOf(lamp);
        EditorViewport.TryProject(from.ToDouble(), out var lampAt);
        foreach (var _ in Drag(lampAt, lampAt + new Vector2(14, 6))) yield return null;
        Report.Check("drag", ed.SelectedUid == lamp && Vector3.Distance(from, ed.PositionOf(lamp)) > 0.9f && Math.Abs(work.Over(ed.PositionOf(lamp).ToDouble()) - over) < 0.1, $"{Vector3.Distance(from, ed.PositionOf(lamp)):0.0} m, {work.Over(ed.PositionOf(lamp).ToDouble()):0.00} m over the ground");

        // The colours of the ground.
        ed.Select(0);
        view.Distance = 5_000f;
        string dots = string.Empty;
        bool all = true;
        clock.Restart();
        int frames = 0;
        for (var show = MapGroundShow.Height; show <= MapGroundShow.Build; show++)
        {
            ed.GroundView.Show = show;
            foreach (var _ in Frames(20)) { frames++; yield return null; }
            dots += $"{show} {ed.GroundView.Count}  ";
            all &= ed.GroundView.Count > 100;
        }
        double coloured = clock.Elapsed.TotalMilliseconds / frames;
        ed.GroundView.Show = MapGroundShow.Nothing;
        clock.Restart();
        foreach (var _ in Frames(20)) yield return null;
        Report.Check("colours", all && ed.GroundView.Count == 0, $"{dots} {coloured:0} ms a frame, {clock.Elapsed.TotalMilliseconds / 20:0} without");

        // One point of a town's roads.
        var town = ed.Document.Entities.First(e => proto.Has<SettlementComponent>(e));
        ed.Select(town.Uid);
        ed.Handle("map:focus");
        foreach (var _ in Landed(ed)) yield return null;
        List<SettlementNode> Nodes() => proto.Get<SettlementComponent>(ed.Document.Find(town.Uid)!).Nodes;
        var before = Nodes();
        Vector3D<double> At(SettlementNode n)
        {
            var way = SettlementPlacement.Direction(n.Latitude, n.Longitude);
            return globe.Globe.At(way, globe.Globe.Radius + globe.Globe.Land(way));
        }
        // The one furthest from the handles in the middle of the town, brought to the middle of this small screen, clear of the panels.
        var outer = before.MaxBy(n => Apart(At(n), ed.PositionOf(town.Uid).ToDouble()))!;
        ed.GoTo(outer.Latitude, outer.Longitude);
        foreach (var _ in Landed(ed)) yield return null;
        view.Distance = 60f;
        foreach (var _ in Frames(3)) yield return null;
        EditorViewport.TryProject(At(outer), out var nodeAt);
        foreach (var _ in Drag(nodeAt, nodeAt + new Vector2(10, 4))) yield return null;
        var then = Nodes();
        int changed = Enumerable.Range(0, before.Count).Count(i => Apart(At(before[i]), At(then[i])) > 0.5);
        Report.Check("road", changed == 1 && ed.SelectedUid == town.Uid, $"{changed} of {before.Count} points moved. {ed.StatusText}");

        ed.Handle("map:close");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("close", Sys<UiScreenSystem>().CurrentScreen == "EditorSelector");
    }
}
