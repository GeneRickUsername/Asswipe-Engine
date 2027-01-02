using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Craft;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Craft;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Stamps things into hulls in the Hull Editor with the mouse, saves one, and opens its door.</summary>
[Scenario("hull-editor", Small = true)]
public static class HullEditorScenarios
{
    private const string Made = "ScenarioHull";

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) { Input.SetFramebufferSize(Window, Window); yield return null; }
    }

    /// <summary>As large as a player's, so that the panels leave room for the hull.</summary>
    private static readonly Vector2D<int> Window = new(1920, 1080);

    public static IEnumerator Run()
    {
        string[] files = [.. new[] { PoseAuthoring.ResolveSourcePrototypesDirectory(), Path.Combine("Assets", "Prototypes") }.Select(d => Path.Combine(d, HullFiles.Folder, Made + ".yml"))];
        void Cleanup() { foreach (string file in files) { try { File.Delete(file); } catch { } } }
        Cleanup();
        EventHandler onExit = (_, _) => Cleanup();
        AppDomain.CurrentDomain.ProcessExit += onExit;
        foreach (var _ in Frames(5)) yield return null;
        var (ed, proto, screens) = (Sys<HullEditorSystem>(), Sys<PrototypeManager>(), Sys<UiScreenSystem>());
        screens.Show(HullEditorSystem.ScreenId);
        foreach (var _ in Frames(6)) yield return null;
        var down = -Vector3.UnitY;
        Vector3D<double> At(float x, float y, float z) => ed.View.Origin + new Vector3D<double>(x, y, z);

        // Everything in the list can be stamped into the deck or the side of a ship, and all of it lands.
        var bad = new List<string>();
        foreach (var design in ed.Designs)
        {
            ed.New("ShipHull");
            ed.Arm(design.ID);
            bool wall = design.Stamp.Height is > 1.2f and < 2f && !design.Stamp.IsHouse;
            var made = wall ? ed.StampAlong(At(9, 0.4f, 0), -Vector3.UnitX) : ed.StampAlong(At(0.4f, 9, -3), down);
            var mesh = HullCageMesher.SharedMesh(ed.Cage!, 9);
            if (made == null || HullStamping.Loose(ed.Cage!).Any() || ed.Cage!.Stamps.Count != 1 + design.Parts.Count || mesh.SolidVertices.Any(v => !(v.Normal.LengthSquared() > 0.9f))) bad.Add(design.ID);
            yield return null;
        }
        Report.Check("stamps", ed.Designs.Count >= 14 && bad.Count == 0, $"{ed.Designs.Count} stamps, not right: {string.Join(", ", bad)}");
        bad.Clear();
        foreach (string hull in HullFiles.All(proto))
        {
            ed.Load(hull);
            if (ed.Cage is not { Faces.Count: > 0 } cage) { bad.Add(hull); continue; }
            // Onto the largest plate there is.
            var panel = HullCageMesher.SharedShell(cage).Panels.Where(p => p.IsPlating && p.Owner == 0).MaxBy(p => p.Area)!;
            ed.Arm("StampPorthole");
            if (ed.StampAlong(ed.View.Origin + (panel.Middle + panel.Normal * 0.2f).ToDouble(), -panel.Normal) == null || HullStamping.Loose(cage).Any()) bad.Add(hull);
            yield return null;
        }
        Report.Check("hulls", bad.Count == 0, string.Join(", ", bad));

        // With the mouse: a click stamps, and a drag moves.
        ed.New("ShipHull");
        (ed.View.Yaw, ed.View.Pitch) = (0.6f, 0.9f);
        foreach (var _ in Frames(4)) yield return null;
        Vector2 Pixel(Vector3 at) { EditorViewport.TryProject(ed.View.Origin + at.ToDouble(), out var screen); return screen; }
        Vector3 Deck(float x, float z) => HullCageMesher.SharedShell(ed.Cage!).Pick(new Vector3(x, 9, z), down)!.Value.Point;
        PlacedStamp Placed(int id) => HullCageMesher.SharedShell(ed.Cage!).Placed.First(p => p.Stamp.Id == id);
        IEnumerable Mouse(Vector2 to, bool held)
        {
            Input.InjectCursor(to);
            Input.InjectMouseButton(MouseButton.Left, held);
            foreach (var f in Frames(2)) yield return f;
        }
        ed.Handle("hull:stamp:StampRoundHatch");
        var spot = Deck(1f, 2f);
        foreach (var _ in Mouse(Pixel(spot), false)) yield return null;
        foreach (var _ in Mouse(Pixel(spot), true)) yield return null;
        foreach (var _ in Mouse(Pixel(spot), false)) yield return null;
        bool clicked = ed.Picked is { } hatch0 && Vector3.Distance(Placed(hatch0.Id).Center, spot) < 0.05f;
        Report.Check("click", clicked, $"{spot} is {(ed.Picked is { } p0 ? Placed(p0.Id).Center : default)}, {ed.StatusText} at {Pixel(spot)} of {Input.FramebufferSize}, over the UI {Input.IsMouseCapturedByUi}, mouse {Input.MousePosition}");
        if (!clicked) yield break;
        var hatch = ed.Picked!;
        var next = Deck(-1f, -2f);
        foreach (var _ in Mouse(Pixel(spot), true)) yield return null;
        foreach (var _ in Mouse(Pixel(next), true)) yield return null;
        foreach (var _ in Mouse(Pixel(next), false)) yield return null;
        Report.Check("drag", ed.Cage!.Stamps.Count == 1 && Vector3.Distance(Placed(hatch.Id).Center, next) < 0.1f, $"{next} is {Placed(hatch.Id).Center}");

        ed.Handle("hull:copy");
        var third = Deck(1f, -6f);
        foreach (var _ in Mouse(Pixel(third), false)) yield return null;
        foreach (var _ in Mouse(Pixel(third), true)) yield return null;
        foreach (var _ in Mouse(Pixel(third), false)) yield return null;
        Report.Check("copy", ed.Cage.Stamps.Count == 2 && Vector3.Distance(Placed(ed.Picked!.Id).Center, third) < 0.1f && Vector3.Distance(Placed(hatch.Id).Center, next) < 0.1f, ed.StatusText);

        // A house comes along with all that is on it.
        ed.Arm("StampWheelhouse");
        var house = ed.StampAlong(At(0, 9, 3), down)!;
        ed.MoveAlong(house.Id, At(0, 9, 5), down);
        var on = HullCageMesher.SharedShell(ed.Cage).Placed.Where(p => p.Stamp.Parent == house.Id).ToList();
        Report.Check("drag.house", on.Count == 6 && on.All(p => !p.Loose && MathF.Abs(p.Center.Z - 5f) < 1.4f) && MathF.Abs(Placed(house.Id).Center.Z - 5f) < 0.01f, string.Join(", ", on.Select(p => p.Center)));
        bool slipped = ed.MoveAlong(house.Id, At(9, 0.4f, 0), -Vector3.UnitX);
        Report.Check("house.stays", !slipped && Placed(house.Id).Out.Y > 0.99f && MathF.Abs(Placed(house.Id).Center.Z - 5f) < 0.01f, $"{Placed(house.Id).Center}");
        int had = ed.Cage.Stamps.Count;
        ed.Arm("StampFunnel");
        Report.Check("house.level", ed.StampAlong(At(9, 0.4f, 0), -Vector3.UnitX) == null && ed.Cage.Stamps.Count == had && ed.StatusText.Contains("level"), ed.StatusText);
        ed.Arm("");
        foreach (var _ in Frames(14)) yield return null;

        var (wide, stamps) = (house.Width, ed.Cage.Stamps.Count);
        ed.Handle("hull:whole");
        ed.PickAlong(At(0, 9, 5), down);
        var moved = new Asswipe.Shared.Components.UI.WidgetSliderEvent(default, "hull:slide:housewidth", 3.4f, true);
        EventBus.Send(ref moved);
        foreach (var _ in Frames(14)) yield return null;
        Report.Check("slider", ed.Picked == house && house.Width == 3.4f && !HullStamping.Loose(ed.Cage).Any() && ed.Changed, $"{ed.Picked?.Name} {house.Width}");
        ed.Edits.Undo();
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("undo", ed.Picked is { } back && back.Width == wide && ed.Cage!.Stamps.Count == stamps, $"{ed.Picked?.Width}, {ed.Cage!.Stamps.Count} stamps");

        ed.Handle("hull:mirror");
        ed.Handle("hull:roof");
        ed.Slide("turn", 30f);
        Report.Check("choices", ed.Picked is { Mirror: true, Roof: false, Turn: 30f }, $"{ed.Picked?.Mirror} {ed.Picked?.Roof} {ed.Picked?.Turn}");
        ed.Handle("hull:remove");
        Report.Check("remove", ed.Cage!.Stamps.Count == 2 && ed.Picked == null, $"{ed.Cage.Stamps.Count}");
        ed.PickAlong(At(9, 0.4f, 0), -Vector3.UnitX);
        ed.Slide("armor", 77f);
        Report.Check("plate", ed.Plate is { ThicknessMm: 77f }, $"{ed.Plate?.ThicknessMm}");
        int corner = ed.Cage.Vertices.FindIndex(v => v.Position.X > 1f);
        var was = ed.Cage.Vertices[corner].Position;
        int twin = ed.Cage.Vertices.FindIndex(v => Vector3.Distance(v.Position, was * new Vector3(-1, 1, 1)) < 0.01f);
        HullPointMover.Move(ed.Cage, corner, was + Vector3.UnitX);
        Report.Check("points", twin >= 0 && MathF.Abs(ed.Cage.Vertices[twin].Position.X + was.X + 1f) < 0.01f, $"{ed.Cage.Vertices[twin].Position}");

        try
        {
            ed.New("ShipHull");
            ed.Arm("StampDeckhouse");
            ed.StampAlong(At(0, 9, 0), down);
            bool taken = ed.Save("CraftHullBoat");
            Report.Check("save.taken", !taken && ed.StatusText.Contains("already"), ed.StatusText);
            bool saved = ed.Save(Made);
            Report.Check("save", saved && !ed.Changed && files.All(File.Exists) && HullFiles.Load(proto, Made)?.Stamps.Count == ed.Cage!.Stamps.Count, ed.StatusText);
            foreach (var _ in Frames(3)) yield return null;

            screens.Show(FactoryFloorSystem.ScreenId);
            foreach (var _ in Frames(5)) yield return null;
            var bay = Sys<FactoryFloorSystem>();
            bay.Hold(Made);
            bay.PlaceAlong(new Vector3(0, 40, 0), down);
            foreach (var _ in Frames(3)) yield return null;
            Report.Check("factory", bay.Parts.Count == 1 && bay.Parts[0].Proto == Made, string.Join(", ", bay.Parts.Select(p => p.Proto)));
            screens.Show("EditorSelector");
            foreach (var _ in Frames(5)) yield return null;

            // In the game its door is shut and solid, opens with a click, and shuts again.
            var (lids, solid) = (Sys<HullLidSystem>(), Sys<HullLidSolidSystem>());
            var ship = proto.SpawnFromPrototype(Made);
            ref var place = ref ship.Get<TransformComponent>();
            (place.Position, place.Rotation, place.Scale) = (new Vector3D<double>(40, 900, 0), Quaternion.Identity, Vector3.One);
            place.WorldMatrix = place.LocalMatrix;
            foreach (var _ in Frames(4)) yield return null;
            Entity door = Entity.Null;
            int count = 0;
            var all = new QueryDescription().WithAll<HullLidComponent, HatchComponent>();
            lids.Core.World.Query(in all, (Entity e, ref HullLidComponent lid) => { if (lid.Hull == ship) (door, count) = (e, count + 1); });
            Report.Check("lids.drawn", Sys<HullLidMeshSystem>().Count == 1, $"{Sys<HullLidMeshSystem>().Count}");
            Report.Check("lids", count == 1 && door.Get<HatchComponent>().IsDoor && solid.Count == 1, $"{count} lids, {solid.Count} solid");
            var frame = door.Get<TransformComponent>();
            var outward = Vector3.Transform(Vector3.UnitY, frame.Rotation);
            var before = frame.Position + (outward * 1.5f).ToDouble();
            bool Blocked() => C.WorldQuery.RaycastWorld(before, -outward, 3f, out var hit) && hit.Distance < 2f;
            Report.Check("door.shut", Blocked() && HatchSystem.UnderCursor(lids.Core.World, before, -outward, 8f, out float far) == door && MathF.Abs(far - 1.5f) < 0.1f, $"blocked {Blocked()}");

            var actor = lids.SpawnEntity();
            lids.AddComponent(actor, new TransformComponent { Position = before, Rotation = Quaternion.Identity, Scale = Vector3.One });
            void Click() { var ev = new AltClickEvent { Actor = actor, Target = door, Click = true }; EventBus.Raise(door, ref ev); }
            Click();
            foreach (var _ in Frames(90)) yield return null;
            Report.Check("door.opens", door.Get<HatchComponent>().OpenProgress > 0.9f && !Blocked() && solid.Count == 0, $"{door.Get<HatchComponent>().OpenProgress}, blocked {Blocked()}");
            Click();
            foreach (var _ in Frames(90)) yield return null;
            Report.Check("door.shuts", door.Get<HatchComponent>().OpenProgress < 0.05f && Blocked(), $"{door.Get<HatchComponent>().OpenProgress}");
            lids.DespawnEntity(ship);
            lids.DespawnEntity(actor);
            foreach (var _ in Frames(4)) yield return null;
            Report.Check("lids.gone", lids.Count == 0 && solid.Count == 0, $"{lids.Count} {solid.Count}");

            var examples = HullFiles.All(proto).Where(id => id != Made && HullFiles.IsOwn(id)).ToList();
            var broken = examples.Where(id => HullFiles.Load(proto, id) is not { Stamps.Count: > 0 } c || HullStamping.Loose(c).Any()).ToList();
            Report.Check("examples", examples.Count >= 3 && broken.Count == 0, $"{string.Join(", ", examples)}; broken: {string.Join(", ", broken)}");
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= onExit;
            Cleanup();
        }
    }
}
