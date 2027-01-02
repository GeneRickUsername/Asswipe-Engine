using System.Numerics;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Prototypes.Craft;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class HullStampTests
{
    private static readonly HullStamp Hatch = new() { Shape = HullStampShape.Round, Fill = HullStampFill.Lid, Width = 0.64f, Height = 0.64f, RimWidth = 0.07f, RimHeight = 0.06f };
    private static readonly HullStamp Window = new() { Fill = HullStampFill.Glass, Width = 0.8f, Height = 0.6f, Corner = 0.08f };
    private static readonly HullStamp Door = new() { Fill = HullStampFill.Lid, Width = 0.85f, Height = 1.85f };
    private static readonly HullStamp House = new() { Width = 3f, Height = 4f, Rise = 2.2f, ThicknessMm = 10f };

    private static HullCage Ship() => CraftDesign.CreateHullPreset("ShipHull");

    private static HullPick Look(HullCage cage, Vector3 from, Vector3 way) => HullCageMesher.SharedShell(cage).Pick(from, Vector3.Normalize(way))!.Value;

    private static HullStamp Put(HullCage cage, HullStamp stamp, Vector3 from, Vector3 way, bool mirror = false) =>
        HullStamping.Put(cage, new HullStampPrototype { Name = "Test", Stamp = stamp }, Look(cage, from, way), _ => null, mirror: mirror)!;

    private static bool Solid(HullCage cage, Vector3 at, float around)
    {
        foreach (var slab in HullCageMesher.BuildMesh(cage).Colliders)
        {
            var local = Vector3.Abs(Vector3.Transform(at - slab.Center, Quaternion.Inverse(slab.Rotation))) - slab.Size * 0.5f;
            if (Vector3.Max(local, Vector3.Zero).Length() < around) return true;
        }
        return false;
    }

    /// <summary>How much of a surface there is, seen from outside.</summary>
    private static float Surface(HullCage cage) => HullCageMesher.SharedShell(cage).Panels.Where(p => p.IsPlating).Sum(p => p.Area);

    [Fact]
    public void AHatchLeavesAHoleAsLargeAsItIs()
    {
        var cage = Ship();
        float before = Surface(cage);
        Put(cage, Hatch, new(0.9f, 9f, 2f), -Vector3.UnitY);
        float hole = MathF.PI * 0.32f * 0.32f;
        Assert.InRange(before - Surface(cage), hole * 0.95f, hole * 1.05f);
        var mesh = HullCageMesher.BuildMesh(cage, 9);
        var lid = Assert.Single(mesh.Lids);
        Assert.InRange(lid.Width, 0.6f, 0.65f);
        Assert.True(lid.Normal.Y > 0.9f);
        Assert.False(Solid(cage, lid.Center, 0.25f));
        Assert.True(Solid(cage, lid.Center + new Vector3(0.8f, 0f, 0f), 0.1f));
        Assert.True(mesh.SolidIndices.All(i => i < mesh.SolidVertices.Count));
        Assert.All(mesh.SolidVertices, v => Assert.InRange(v.Normal.Length(), 0.99f, 1.01f));
    }

    [Theory]
    [InlineData("ShermanCast", 0f, 3f, -1.6f, 0f, -1f, 0f)]
    [InlineData("ShermanTurret", 3f, 0.45f, 0f, -1f, 0f, 0f)]
    [InlineData("PlaneSmooth", 3f, 0f, -1f, -1f, 0f, 0f)]
    [InlineData("ShermanWelded", 3f, 1.1f, 0f, -1f, 0f, 0f)]
    public void RoundHullsAreCutToo(string preset, float x, float y, float z, float dx, float dy, float dz)
    {
        var cage = CraftDesign.CreateHullPreset(preset);
        // The hatch that the Sherman comes with is in the way.
        foreach (var face in cage.Faces) if (face.Sector == HullSectorKind.Hatch) face.Sector = HullSectorKind.Solid;
        cage.MarkDirty();
        float before = Surface(cage);
        var at = Look(cage, new(x, y, z), new(dx, dy, dz)).Point;
        var stamp = Put(cage, new HullStamp { Shape = HullStampShape.Round, Fill = HullStampFill.Hole, Width = 0.3f, Height = 0.3f }, new(x, y, z), new(dx, dy, dz));
        Assert.Empty(HullStamping.Loose(cage));
        float hole = MathF.PI * 0.15f * 0.15f;
        Assert.InRange(before - Surface(cage), hole * 0.9f, hole * 1.15f);
        Assert.False(cage.RaycastArmor(at - new Vector3(dx, dy, dz) * 0.3f, new(dx, dy, dz), 0.6f, out _));
        Assert.Equal(stamp, cage.Stamps[0]);
    }

    [Fact]
    public void GlassFillsItsHole()
    {
        var cage = Ship();
        float before = Surface(cage);
        Put(cage, Window, new(9f, 0.6f, 0f), -Vector3.UnitX, mirror: true);
        Assert.InRange(Surface(cage), before * 0.999f, before * 1.001f);
        Assert.Equal(2, HullCageMesher.SharedShell(cage).Placed.Count);
        foreach (float side in (float[])[9f, -9f])
        {
            Assert.True(cage.RaycastArmor(new(side, 0.6f, 0f), new(-side, 0f, 0f), 20f, out var hit));
            Assert.Equal(HullSectorKind.Glass, hit.Sector);
        }
        Assert.True(HullCageMesher.BuildMesh(cage).GlassIndices.Count > 0);
    }

    [Fact]
    public void AHouseHasADoorwayAndAFloorAndStandsOnTheDeck()
    {
        var cage = Ship();
        cage.ComputeMassProperties(out float light, out _, out _, out var low);
        float volume = cage.ComputeEnclosedVolume();
        var house = Put(cage, House, new(0f, 9f, -5f), -Vector3.UnitY);
        Put(cage, Window, new(9f, 3f, -5f), -Vector3.UnitX, mirror: true);
        var door = Put(cage, Door, new(0f, 2.9f, -15f), Vector3.UnitZ);
        Assert.Equal(house.Id, door.Parent);
        var shell = HullCageMesher.SharedShell(cage);
        Assert.All(shell.Placed, p => Assert.False(p.Loose));
        var way = shell.Placed.First(p => p.Stamp == door);
        Assert.True(way.IsDoor);
        Assert.InRange(way.Center.Z, -7.01f, -6.99f);

        // A person (0.3 m round) goes through the doorway, and not through the wall beside it.
        for (float z = -7.6f; z < -5.5f; z += 0.2f)
            for (float y = 2.35f; y < 3.3f; y += 0.3f) Assert.False(Solid(cage, new(way.Center.X, y, z), 0.3f), $"{y} {z}");
        Assert.True(Solid(cage, new(1f, 2.9f, -7f), 0.05f));
        // The deck crowns in the middle, and the walls come down to it everywhere.
        for (float x = -1.45f; x <= 1.45f; x += 0.1f)
        {
            float deck = Look(Ship(), new(x, 9f, -3f), -Vector3.UnitY).Point.Y;
            Assert.Contains(shell.Panels, p => p.Owner == 1 && p.Normal.Z > 0.9f && p.Corners.Any(c => c.Outer.X <= x + 0.3f) && p.Corners.Any(c => c.Outer.X >= x - 0.3f) && p.Corners.Min(c => c.Outer.Y) < deck + 0.02f);
        }
        cage.ComputeMassProperties(out float heavy, out _, out _, out var high);
        Assert.True(heavy > light + 1000f);
        Assert.InRange(high.Y - low.Y, 1.5f, 1.8f); // The bow was the highest.
        Assert.InRange(cage.ComputeEnclosedVolume() - volume, 25f, 27.5f);
    }

    [Fact]
    public void StampsFollowTheHullAndTheHouse()
    {
        var cage = Ship();
        var house = Put(cage, House, new(0f, 9f, -5f), -Vector3.UnitY);
        Put(cage, Window, new(9f, 3f, -5f), -Vector3.UnitX, mirror: true);
        HullStamping.Resize(cage, house, 4f, 6f, 2.6f);
        Assert.Empty(HullStamping.Loose(cage));
        Assert.Contains(HullCageMesher.SharedShell(cage).Placed, p => MathF.Abs(p.Center.X - 2f) < 0.01f);

        HullStamping.Stretch(cage, new(1.2f, 1.5f, 1.3f));
        Assert.Empty(HullStamping.Loose(cage));
        Assert.InRange(HullCageMesher.SharedShell(cage).Placed[0].Center.Z, -6.6f, -6.4f);

        HullStamping.Copy(cage, house);
        Assert.Equal(4, cage.Stamps.Count);
        HullStamping.Remove(cage, house.Id);
        Assert.Equal(2, cage.Stamps.Count);
        Assert.Equal(cage.Stamps[0].Id, cage.Stamps[1].Parent);
    }

    [Fact]
    public void AMirroredHouseHasItsPartsOnTheOtherSide()
    {
        var cage = Ship();
        Put(cage, new HullStamp { Width = 1.4f, Height = 2f, Rise = 2f, ThicknessMm = 10f }, new(1.8f, 9f, 0f), -Vector3.UnitY, mirror: true);
        Put(cage, new HullStamp { Fill = HullStampFill.Glass, Width = 0.5f, Height = 0.5f }, new(9f, 3f, 0.4f), -Vector3.UnitX);
        var windows = HullCageMesher.SharedShell(cage).Placed.Where(p => p.Stamp.Id == 2).OrderBy(p => p.Center.X).ToList();
        Assert.Equal(2, windows.Count);
        Assert.InRange(windows[0].Center.X + windows[1].Center.X, -0.01f, 0.01f);
        Assert.InRange(windows[0].Center.Z - windows[1].Center.Z, -0.01f, 0.01f);
        Assert.Equal(2, windows.Select(w => w.Key).Distinct().Count());
    }

    [Fact]
    public void StampsBesideEachOtherLeaveNoPlatesInTheHoles()
    {
        // The second and third are cut out of what the first left.
        var cage = HullPresets.CreateArmorPlate(4f, 2f, 40f);
        var hole = new HullStamp { Fill = HullStampFill.Hole, Width = 0.6f, Height = 0.6f };
        foreach (float x in (float[])[-1f, 0f, 1f]) Put(cage, hole, new(x, x * 0.3f, 3f), -Vector3.UnitZ);
        Assert.InRange(Surface(cage), 8f - 3f * 0.36f - 0.001f, 8f - 3f * 0.36f + 0.001f);
        // Four sides for each hole. What the sides are made of may be split, and none goes across a hole.
        float sides = HullCageMesher.SharedShell(cage).Trims.Sum(t => Vector3.Distance(t.A, t.D));
        Assert.InRange(sides, 3f * 2.4f - 0.01f, 3f * 2.4f + 0.01f);
        foreach (float x in (float[])[-1f, 0f, 1f]) Assert.False(Solid(cage, new(x, x * 0.3f, 0f), 0.27f));
        Assert.True(Solid(cage, new(0.5f, 0.15f, 0f), 0.05f));
    }

    [Fact]
    public void AStampedHullIsSavedAndLoaded()
    {
        var cage = Ship();
        Put(cage, House, new(0f, 9f, -5f), -Vector3.UnitY);
        Put(cage, Window, new(9f, 3f, -5f), -Vector3.UnitX, mirror: true);
        string text = CraftDesign.SerializeHull(cage);
        var again = CraftDesign.DeserializeHull(text)!;
        Assert.Equal(text, CraftDesign.SerializeHull(again));
        Assert.Equal(HullCageMesher.BuildMesh(cage).SolidVertices.Count, HullCageMesher.BuildMesh(again).SolidVertices.Count);
        Assert.DoesNotContain("\"st\"", CraftDesign.SerializeHull(Ship()));
    }

    [Fact]
    public void WithoutPlatingUnderItAStampIsLoose()
    {
        var cage = Ship();
        var hatch = Put(cage, Hatch, new(0.9f, 9f, 2f), -Vector3.UnitY);
        hatch.Position = new(20f, 1f, 0f);
        cage.MarkDirty();
        Assert.Equal(hatch, Assert.Single(HullStamping.Loose(cage)));
        Assert.Empty(HullCageMesher.BuildMesh(cage).Lids);
    }
}
