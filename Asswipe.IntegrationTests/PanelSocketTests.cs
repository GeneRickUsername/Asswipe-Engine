using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where a machine's model says its wiring panel can go, and putting it there.</summary>
public sealed class PanelSocketTests
{
    private static string At(params string[] path) => Path.Combine([ScenarioRun.RepositoryRoot(), .. path]);
    private static void Near(Vector3 wanted, Vector3 got) => Assert.True(Vector3.Distance(wanted, got) < 1e-3f, $"{got}, not {wanted}");

    /// <summary>The same three empties, exported from Blender (front -Y, top Z) both ways.</summary>
    [Theory]
    [InlineData("panel_sockets.fbx")]
    [InlineData("panel_sockets.glb")]
    public void EmptiesFromBlenderAreSockets(string file)
    {
        var sockets = ModelPanelSockets.Of(At("Asswipe.IntegrationTests", "Fixtures", file));
        Assert.Equal(["", "right", "tilted"], sockets.Select(s => s.Name));
        Near(new(0f, 0.32f, 0.5f), sockets[0].Center);
        Near(Vector3.UnitZ, sockets[0].Normal);
        Near(Vector3.UnitY, sockets[0].Up);
        Near(new(0.5f, 0.32f, 0f), sockets[1].Center);
        Near(Vector3.UnitX, sockets[1].Normal);
        // Leaning back by 30 degrees, and a child of the box.
        Near(new(0f, 0.5f, MathF.Sqrt(3f) / 2f), sockets[2].Normal);
        Near(new(0f, MathF.Sqrt(3f) / 2f, -0.5f), sockets[2].Up);
    }

    [Theory]
    [InlineData("PanelSocket", "")]
    [InlineData("Panel Socket_Left", "left")]
    [InlineData("panel_socket.001", "001")]
    [InlineData("Panel", null)]
    public void SocketsAreFoundByName(string node, string? name) => Assert.Equal(name, ModelPanelSockets.NameOf(node));

    /// <summary>A panel stands the way its socket is turned: on its side, or flat with its top away from whoever works on it.</summary>
    [Fact]
    public void APanelIsTurnedTheWayItsSocketIs()
    {
        var t = new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One };
        var side = PanelSockets.FrameOf(in t, new PanelSocket { Normal = Vector3.UnitZ, Up = Vector3.UnitX });
        Near(Vector3.UnitX, side.Up);
        Near(-Vector3.UnitY, side.Right);
        var flat = PanelSockets.FrameOf(in t, new PanelSocket { Normal = Vector3.UnitY, Up = -Vector3.UnitZ });
        Near(-Vector3.UnitZ, flat.Up);
        Near(Vector3.UnitX, flat.Right);
    }
}
