using System.Numerics;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Widgets on panels in the world: where they are in the picture, and what the mouse is on.</summary>
public sealed class WorldPanelTests
{
    private const float FovY = 1f, Aspect = 1.6f;
    private static readonly Vector2 Picture = new(1600f, 1000f);
    private static readonly Vector3D<double> Eye = new(100_000.0, 2.0, -50_000.0); // far out, where floats are coarse

    private static Matrix4x4 View() => CameraSystem.ViewFromEye(new Vector3D<double>(0, 0, -1), new Vector3D<double>(0, 1, 0), FovY, Aspect, 0.05, 5000).ToFloat();

    private static WorldPanelComponent Panel(Vector3 from, float turn = 0f) => new()
    {
        Pixels = new Vector2(400f, 200f), Size = new Vector2(0.4f, 0.2f),
        At = BoardFrame.From(Eye + from.ToDouble(), Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn))
    };

    private static Vector2 Project(Matrix4x4 place, Vector2 pixel)
    {
        var clip = Vector4.Transform(new Vector4(pixel, 0f, 1f), place);
        return (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) / 2f * Picture;
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(0.9f, false)]
    [InlineData(-0.6f, true)]
    public void TheMouseFindsThePixelThatIsDrawnUnderIt(float turn, bool inFront)
    {
        var panel = Panel(new Vector3(0.2f, -0.1f, -1.5f), turn) with { InFront = inFront };
        var place = WorldPanels.Place(in panel, Eye, View());
        foreach (var pixel in new[] { Vector2.Zero, new Vector2(400f, 200f), new Vector2(37f, 150f) })
        {
            var found = WorldPanels.PixelAt(in place, Project(place, pixel), Picture);
            Assert.NotNull(found);
            Assert.True(Vector2.Distance(pixel, found.Value) < 0.5f, $"{pixel} came back as {found}");
        }
        // Upright and not mirrored: the first pixel is up and left of the last.
        Assert.True(Project(place, Vector2.Zero).X < Project(place, panel.Pixels).X && Project(place, Vector2.Zero).Y < Project(place, panel.Pixels).Y);
    }

    [Fact]
    public void OnlyTheFrontOfANearPanelIsSeen()
    {
        Assert.True(WorldPanels.Seen(Panel(new Vector3(0f, 0f, -1f)), Eye));
        Assert.False(WorldPanels.Seen(Panel(new Vector3(0f, 0f, -1f), MathF.PI), Eye));
        Assert.False(WorldPanels.Seen(Panel(new Vector3(0f, 0f, -100f)), Eye));
        var behind = Panel(new Vector3(0f, 0f, 1f));
        var place = WorldPanels.Place(in behind, Eye, View());
        Assert.Null(WorldPanels.PixelAt(in place, Picture / 2f, Picture));
    }

    [Fact]
    public void OneInFrontIsNearerThanAnythingAndNotClipped()
    {
        var panel = Panel(new Vector3(0f, 0f, -2f)) with { InFront = true };
        var clip = Vector4.Transform(new Vector4(10f, 10f, 0f, 1f), WorldPanels.Place(in panel, Eye, View()));
        Assert.InRange(clip.Z / clip.W, 0.99f, 0.9999f);
    }

    [Fact]
    public void ACanvasHasRoomAndKeepsItsShape()
    {
        var pixels = WorldPanels.Fit(new Vector2(0.08f, 0.12f), new Vector2(384f, 560f));
        Assert.True(pixels.X >= 384f && pixels.Y >= 560f);
        Assert.Equal(0.08f / 0.12f, pixels.X / pixels.Y, 1e-4f);
    }

    [Theory]
    [InlineData(0f, -0.4f, -2f)]
    [InlineData(5f, 3f, -1f)] // beside the picture
    public void ALiftedScreenFacesTheCameraInsideThePicture(float x, float y, float z)
    {
        var glass = BoardFrame.From(Eye + new Vector3D<double>(x, y, z), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -1f));
        var how = new ScreenLiftComponent();
        var (at, size) = ScreenLift.Place(glass, new Vector2(0.08f, 0.12f), in how, Eye, -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, FovY, Aspect);
        var panel = new WorldPanelComponent { Pixels = new Vector2(80f, 120f), Size = size, At = at };
        Assert.True(WorldPanels.Seen(in panel, Eye));
        var place = WorldPanels.Place(in panel, Eye, View());
        Vector2 from = Project(place, Vector2.Zero), to = Project(place, panel.Pixels);
        Assert.True(from.X >= -1f && from.Y >= -1f && to.X <= Picture.X + 1f && to.Y <= Picture.Y + 1f, $"{from} to {to}");
        Assert.Equal(how.MostHeight * Picture.Y, to.Y - from.Y, 1f);
    }
}
