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
        Assert.True(StateCopy.Same(building.House, HouseDesigns.Fitted(building.House)), "something of it does not fit");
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
        for (int i = 0; i < 150; i++)
        {
            var d = new HouseDesign { Shape = new HouseShape { Flare = Any(1), LeanRight = Any(12), Bulge = Any(1), Twist = Any(12), Wobble = Any(1), Sag = Any(2), Curl = Any(1), Versions = random.Next(9) } };
            for (int f = random.Next(6); f > 0; f--) d.Floors.Add(new HouseFloor { Width = Any(14), Depth = Any(14), Height = Any(5), Lift = Any(0.2f), Brackets = random.Next(-2, 20), Stairs = random.Next(2) == 0 ? null : new HouseStairs { X = Any(9), Z = Any(9), Run = Any(9), Width = Any(2) } });
            for (int o = random.Next(14); o > 0; o--)
                d.Openings.Add(new HouseOpening { Floor = random.Next(-1, 5), Side = (HouseSide)random.Next(4), Kind = (HouseOpeningKind)random.Next(2), Along = Any(8), Sill = Any(3), Width = Any(4), Height = Any(4), Top = (HouseTop)random.Next(3), Shutters = random.Next(2) == 0 });
            d.Roof = new HouseRoof { Kind = (HouseRoofKind)random.Next(2), Height = Any(7), Overhang = Any(1), Lift = Any(0.4f) };
            for (int w = random.Next(5); w > 0; w--) d.Roof.Dormers.Add(new HouseDormer { Along = Any(6), Width = Any(3) });
            for (int p = random.Next(5); p > 0; p--) d.Parts.Add(new HousePart { Kind = (HousePartKind)random.Next(5), Floor = random.Next(5), Side = (HouseSide)random.Next(4), Along = Any(6), Forward = Any(6), Up = Any(4), Width = Any(4), Height = Any(4), Out = Any(2), Peak = Any(4) });

            var built = SettlementMeshBuilder.BuildHouse(d, random.Next(4));
            Assert.Contains(built.Doors, o => o.YawDeg == 0f && o.Width >= 0.95f && o.Height >= 2.05f);
            Assert.Equal(Math.Clamp(d.Floors.Count, 1, HouseDesigns.MostFloors) - 1, built.Stairs.Length);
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
