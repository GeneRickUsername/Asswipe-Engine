using System.Numerics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems.Editor;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The designs of town houses: what is built of them, how crooked they get, and how the Map Editor changes them.</summary>
public sealed class HouseDesignTests
{
    private static string Directory => Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Maps", "Houses");

    public static TheoryData<string> Designs => [.. System.IO.Directory.GetFiles(Directory, "*.yml").Select(Path.GetFileNameWithoutExtension)];

    private static SettlementBuildingPrototype Load(string id) => HouseFiles.Read(File.ReadAllText(Path.Combine(Directory, id + ".yml")));

    private static PrototypeManager Prototypes()
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Directory);
        return protos;
    }

    private static HouseShape Storybook => StateCopy.Of(HouseDesigns.Presets[^1].Shape);

    [Theory, MemberData(nameof(Designs))]
    public void ADesignIsBuiltAsWrittenAndComesBackFromItsFile(string id)
    {
        var building = Load(id);
        Assert.Equal(id, building.ID);
        Assert.True(StateCopy.Same(building, HouseFiles.Read(HouseFiles.Write(building))), HouseFiles.Write(building));
        // What is built of it, as text, so that a difference can be read.
        string written = HouseFiles.Write(building);
        building.House = HouseDesigns.Fitted(building.House);
        Assert.Equal(written, HouseFiles.Write(building));
    }

    [Fact]
    public void ZeroAndNoneAreWrittenToo()
    {
        var building = Load("VillageCottage");
        (building.Weight, building.MaxDensity, building.Styles, building.House.Roof.Lift) = (0f, 0f, [], 0f);
        Assert.True(StateCopy.Same(building, HouseFiles.Read(HouseFiles.Write(building))), HouseFiles.Write(building));
    }

    [Theory, MemberData(nameof(Designs))]
    public void ACrookedHouseKeepsItsFloorsLevelAndItsOpeningsFilled(string id)
    {
        var design = Load(id).House;
        foreach (var o in design.Openings) o.Top = HouseTop.Round;
        design.Shape = new HouseShape();
        var straight = SettlementMeshBuilder.BuildHouse(design);
        design.Shape = Storybook;
        for (int version = 0; version < design.Shape.Versions; version++)
        {
            var bent = SettlementMeshBuilder.BuildHouse(design, version);
            Assert.Equal(straight.Stairs.Select(s => (s.Foot.Y, s.Head.Y)), bent.Stairs.Select(s => (s.Foot.Y, s.Head.Y)));
            Assert.Equal(straight.Doors.Select(o => o.HingeLocal.Y), bent.Doors.Select(o => o.HingeLocal.Y));
            Assert.Equal(straight.Windows.Length, bent.Windows.Length);
            Assert.All(bent.Doors, o => Assert.NotNull(o.Leaf));
            Assert.All(bent.Windows, o => Assert.NotNull(o.Pane));
            Assert.All(bent.Vertices, v => Assert.True(float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z) && MathF.Abs(v.Normal.Length() - 1f) < 0.01f));
            // No glass and no door is left behind by its wall.
            Assert.All(bent.Windows, w => Assert.All(w.Pane!.Vertices, v => Assert.True(v.Position.Length() < 0.5f * MathF.Sqrt(w.Width * w.Width + w.Height * w.Height) + 0.4f)));
        }
    }

    [Fact]
    public void AnythingTypedStillMakesAHouseThatCanBeEntered()
    {
        var random = new Random(5);
        float Any(float most) => (random.NextSingle() * 2f - 0.5f) * most;
        HouseDesign AnyHouse()
        {
            var d = new HouseDesign { Shape = new HouseShape { Flare = Any(1), LeanRight = Any(12), Bulge = Any(1), Twist = Any(12), Wobble = Any(1), Sag = Any(2), Curl = Any(1), Versions = random.Next(9) } };
            for (int f = random.Next(6); f > 0; f--) d.Floors.Add(new HouseFloor { Width = Any(14), Depth = Any(14), Height = Any(5), Lift = Any(0.2f), Brackets = random.Next(-2, 20), Stairs = random.Next(2) == 0 ? null : new HouseStairs { X = Any(9), Z = Any(9), Run = Any(9), Width = Any(2) } });
            for (int o = random.Next(14); o > 0; o--)
                d.Openings.Add(new HouseOpening { Floor = random.Next(-1, 5), Side = (HouseSide)random.Next(4), Kind = (HouseOpeningKind)random.Next(3), Along = Any(8), Sill = Any(3), Width = Any(4), Height = Any(4), Top = (HouseTop)random.Next(3), Shutters = random.Next(2) == 0 });
            d.Roof = new HouseRoof { Kind = (HouseRoofKind)random.Next(6), Height = Any(7), Overhang = Any(1), Lift = Any(0.4f), Turned = random.Next(2) == 0 };
            for (int w = random.Next(5); w > 0; w--) d.Roof.Dormers.Add(new HouseDormer { Along = Any(6), Width = Any(3) });
            for (int p = random.Next(8); p > 0; p--) d.Parts.Add(new HousePart { Kind = (HousePartKind)random.Next(11), Floor = random.Next(5), Side = (HouseSide)random.Next(4), Along = Any(6), Forward = Any(6), Up = Any(4), Width = Any(4), Height = Any(4), Out = Any(2), Peak = Any(4), Curve = Any(90), ToLeft = random.Next(2) == 0 });
            return d;
        }
        for (int i = 0; i < 150; i++)
        {
            var d = AnyHouse();
            for (int w = random.Next(4); w > 0; w--)
                d.Wings.Add(new HouseWing { Side = (HouseSide)random.Next(4), Along = Any(8), Passage = Any(3), House = AnyHouse() });

            var built = SettlementMeshBuilder.BuildHouse(d, random.Next(4));
            Assert.Equal(d.Wings.Select(w => w.House).Prepend(d).Sum(h => Math.Clamp(h.Floors.Count, 1, HouseDesigns.MostFloors) - 1), built.Stairs.Length);
            var fitted = HouseDesigns.Fitted(d);
            if (d.Wings.Count == 0) Assert.Contains(built.Doors, o => o.YawDeg == 0f && o.Width >= 0.95f && o.Height >= 2.05f && o.HingeLocal.Y < 0.3f);
            // Every house of it has a way in, from outside or through one that has.
            var ways = HouseDesigns.Passages(fitted).Where(p => p.FromFloor == 0 && p.ToFloor == 0).Select(p => p.To).ToHashSet();
            var open = HouseDesigns.Volumes(fitted).Select(v => v.House.Openings.Any(o => o.Floor == 0 && o.Kind != HouseOpeningKind.Window)).ToArray();
            bool main = open[0] || ways.Any(w => open[w]);
            Assert.True(main, $"{i} has no way in");
            for (int w = 1; w < open.Length; w++) Assert.True(open[w] || ways.Contains(w), $"wing {w} of {i}");
            Assert.DoesNotContain(built.Vertices, v => !float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z));
            Assert.All(built.Colliders, c => Assert.True(c.Size.X > 0f && c.Size.Y > 0f && c.Size.Z > 0f));
        }
    }

    [Theory, InlineData("VillageTavern", true), InlineData("TownShopCorner", true), InlineData("TownhouseBrick", false)]
    public void ASideDoorHasALandingToStepOutOn(string id, bool side)
    {
        var d = Load(id).House;
        Assert.Equal(side ? -1.75f : null, HouseDesigns.SideDoor(d));
        var landing = SettlementMeshBuilder.BuildHouse(d).Colliders.Where(c => c.Center.X - c.Size.X * 0.5f > d.Floors[0].Width * 0.5f - 0.1f && c.Center.Y < 0f).ToList();
        Assert.Equal(side ? 2 : 0, landing.Count);
        Assert.All(landing, c => Assert.Equal(-1.75f, c.Center.Z, 3));
    }

    /// <summary>Triangles of the drawn mesh that a line crosses.</summary>
    private static int Crossings(SettlementMeshBuilder.BuildingSpec spec, Vector3 from, Vector3 to)
    {
        int count = 0;
        Vector3 way = to - from;
        for (int i = 0; i < spec.Indices.Length; i += 3)
        {
            Vector3 a = spec.Vertices[spec.Indices[i]].Position, ab = spec.Vertices[spec.Indices[i + 1]].Position - a, ac = spec.Vertices[spec.Indices[i + 2]].Position - a;
            Vector3 h = Vector3.Cross(way, ac);
            float det = Vector3.Dot(ab, h);
            if (MathF.Abs(det) < 1e-9f) continue;
            Vector3 s = from - a, q = Vector3.Cross(s, ab);
            float u = Vector3.Dot(s, h) / det, v = Vector3.Dot(way, q) / det, t = Vector3.Dot(ac, q) / det;
            if (u >= 0f && v >= 0f && u + v <= 1f && t is > 0f and < 1f) count++;
        }
        return count;
    }

    [Theory, MemberData(nameof(Designs))]
    public void WaysIntoWingsAreOpen(string id)
    {
        var d = Load(id).House;
        d.Shape = new HouseShape();
        var spec = SettlementMeshBuilder.BuildHouse(d);
        var ways = HouseDesigns.Passages(HouseDesigns.Fitted(d));
        for (int w = 0; w < d.Wings.Count; w++) Assert.Contains(ways, p => p.To == w + 1 && p.ToFloor == 0);
        foreach (var p in ways)
        {
            var outward = new Vector3(HouseDesigns.Outward(p.Side).X, 0f, HouseDesigns.Outward(p.Side).Y);
            var middle = new Vector3(p.At.X, HouseDesigns.Levels(d)[p.FromFloor].Floor + 1.2f, p.At.Y);
            Assert.Equal(0, Crossings(spec, middle - outward * 0.9f, middle + outward * 0.9f));
            Assert.DoesNotContain(spec.Colliders, c => Vector3.Abs(c.Center - middle) is var off && off.X < c.Size.X * 0.5f + 0.2f && off.Y < c.Size.Y * 0.5f && off.Z < c.Size.Z * 0.5f + 0.2f);
        }
        Assert.Equal(d.Parts.Count(p => p.Kind == HousePartKind.Steps), spec.OutsideSteps.Length);
    }

    [Theory, InlineData(false, 0f), InlineData(true, 0f), InlineData(false, 90f), InlineData(true, 55f)]
    public void OutsideStepsGoUpToTheirDoor(bool left, float curve)
    {
        var d = Load("TownhouseBrick").House;
        d.Parts.Add(new HousePart { Kind = HousePartKind.Steps, Floor = 1, Side = HouseSide.Back, Width = 1.5f, Curve = curve, ToLeft = left });
        var spec = SettlementMeshBuilder.BuildHouse(d);
        var way = Assert.Single(spec.OutsideSteps);
        var door = Assert.Single(spec.Doors, o => o.HingeLocal.Y > 1f);
        Assert.InRange(way[0].Y, 0.05f, 0.3f);
        for (int i = 1; i < way.Length; i++) Assert.InRange(way[i].Y - way[i - 1].Y, 0.05f, HouseDesigns.HighestStep + 0.001f);
        Assert.InRange(door.HingeLocal.Y - way[^1].Y, -0.05f, 0.05f);
        Assert.True(Vector2.Distance(new(door.HingeLocal.X, door.HingeLocal.Z), new(way[^1].X, way[^1].Z)) < 2f);
        // The plot is as wide as the way down.
        var size = HouseDesigns.Size(d);
        Assert.All(way, p => Assert.True(MathF.Abs(p.X) < size.X * 0.5f && MathF.Abs(p.Z) < size.Z * 0.5f));
    }

    [Fact]
    public void AHouseWithoutWingsIsMadeOfTheUsualMaterials()
    {
        var d = Load("VillageCottage").House;
        Assert.Equal(SettlementMeshBuilder.UsualSlots, SettlementMeshBuilder.BuildHouse(d).Slots);
        d.Parts.Add(HouseDesigns.NewPart(HousePartKind.Bricks, d));
        d.Wings.Add(HouseDesigns.NewWing(d, HouseSide.Right));
        var spec = SettlementMeshBuilder.BuildHouse(d);
        Assert.Equal(SettlementMeshBuilder.SlotsOfAHouse * 2, spec.Slots);
        var used = spec.Indices.Select(i => (int)(spec.Vertices[i].UV1.X * spec.Slots)).ToHashSet();
        Assert.Contains(7, used);
        Assert.Contains(8, used);
        Assert.DoesNotContain(15, used);
    }

    [Fact]
    public void ResizingKeepsEverythingInPlace()
    {
        var d = Load("CityMidriseBlock").House;
        HouseDesigns.Resize(d, 12f, 11f);
        var fitted = HouseDesigns.Fitted(d);
        Assert.Equal((12f, 11f), (fitted.Floors[0].Width, fitted.Floors[0].Depth));
        Assert.Equal(d.Openings.Count, fitted.Openings.Count);
        Assert.Equal(d.Floors[1].Stairs!.X, fitted.Floors[1].Stairs!.X, 3);
    }

    [Fact]
    public void TheEditorChangesCopiesAndTakesBack()
    {
        var protos = Prototypes();
        var told = new List<string>();
        var houses = new MapHouses(protos, told.Add);
        houses.Start();
        bool Set(string row, string value) => PropertyRowSet(houses, row, value);
        SettlementBuildingPrototype Of(string id) => protos.TryIndex<SettlementBuildingPrototype>(id);

        string own = houses.Copy("VillageTavern");
        Assert.True(houses.Edit(own));
        Assert.Equal(0f, Of(own).Weight);
        var copied = houses.Now;
        float plot = Of(own).Footprint.X;
        Assert.True(Set("Crookedness", "Storybook") && Set("Width", "9"));
        Assert.True(Of(own).Footprint.X > plot + 1f);
        Assert.Equal(8f, Of("VillageTavern").House.Floors[0].Width);
        Assert.True(Of("VillageTavern").House.Shape.Straight);

        Assert.True(Set("Edit", "Doors and windows") && Set("All tops", "round arch"));
        Assert.All(Of(own).House.Openings, o => Assert.Equal(HouseTop.Round, o.Top));
        Assert.True(Set("Edit", "Floors and stairs"));
        houses.Add(copy: false);
        Assert.Equal(3, Of(own).House.Floors.Count);
        houses.Remove();
        Assert.Equal(2, Of(own).House.Floors.Count);
        Assert.True(Set("Edit", "Colours") && Set("Walls", "Golden ochre"));
        Assert.Equal("Golden ochre", Of(own).House.Walls);

        Assert.True(Set("Edit", "Wings and towers"));
        houses.Add(copy: false);
        Assert.True(Set("Width", "6") && Set("Edit", "Roof") && Set("Of the", "wing 1, right") && Set("Roof", "onion dome") && Set("Height", "8"));
        Assert.Equal((HouseRoofKind.Onion, 6f), (Of(own).House.Wings[0].House.Roof.Kind, Of(own).House.Wings[0].House.Floors[0].Width));
        Assert.Equal(HouseRoofKind.Hip, Of(own).House.Roof.Kind);
        Assert.True(Of(own).Footprint.X > plot + 8f);

        string made = houses.New();
        Assert.True(houses.Edit(made) && Set("Start over as", "Clock Tower"));
        Assert.Equal((4, "Building 1"), (Of(made).House.Floors.Count, Of(made).DisplayName));
        Assert.True(houses.Edit(own));

        var changed = houses.Now;
        houses.Restore(copied);
        Assert.True(Of(own).House.Shape.Straight && Of(own).Footprint.X == plot);
        houses.Restore(changed);
        Assert.Equal("Golden ochre", Of(own).House.Walls);
        houses.Revert();
        Assert.Null(Of(own));
        Assert.False(houses.Open || houses.Unsaved);
        Assert.Contains(own, told);
    }

    private static bool PropertyRowSet(MapHouses houses, string row, string value)
    {
        bool done = Asswipe.Client.Systems.UI.PropertyTable.Apply(houses.Rows.First(r => r.Name == row), value);
        houses.Build();
        return done;
    }
}
