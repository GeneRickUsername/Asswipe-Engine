using System.Numerics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Arch.Core.Extensions;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The front of a machine people build: where holes can go, and what fits in them.</summary>
public sealed class MachineShellTests
{
    [Fact]
    public void ALineFromTheFrontFindsAPlaceOnIt()
    {
        var shell = new MachineShellComponent();
        Assert.True(MachineShells.Hit(shell, new Vector3(0.2f, 0.8f, 2f), -Vector3.UnitZ, out var point, out float distance));
        Assert.Equal(1.5f, distance, 0.001f);
        Assert.Equal(new Vector2(0.2f, 0.8f), MachineShells.OnFront(shell, point));
        Assert.True(MachineShells.Hit(shell, new Vector3(3f, 0.8f, 0f), -Vector3.UnitX, out point, out _));
        Assert.Null(MachineShells.OnFront(shell, point));
        Assert.False(MachineShells.Hit(shell, new Vector3(0f, 2f, 2f), -Vector3.UnitZ, out _, out _));
    }

    [Fact]
    public void HolesKeepApartAndOffTheBay()
    {
        var shell = new MachineShellComponent();
        Assert.True(MachineShells.Room(shell, new Vector2(0f, 0.8f)));
        Assert.False(MachineShells.Room(shell, new Vector2(0f, 0.4f)));
        shell.Fittings.Add(new MachineFitting { At = new Vector2(0f, 0.8f), Item = "" });
        Assert.False(MachineShells.Room(shell, new Vector2(0.05f, 0.8f)));
        Assert.True(MachineShells.Room(shell, new Vector2(0.2f, 0.8f)));
        Assert.Equal((0, -1), (MachineShells.HoleAt(shell, new Vector2(0.03f, 0.8f)), MachineShells.HoleAt(shell, new Vector2(0.2f, 0.8f))));
        // The bay's opening is below the part holes can go in.
        Assert.True(shell.Bay.Y + BoardBays.HalfSize.Y < shell.PanelMin.Y);
    }

    [Fact]
    public void EveryDoodadBecomesSomethingThatWorks()
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        foreach (string id in new[] { "ButtonDoodad", "SwitchDoodad", "LeverDoodad", "LampDoodad", "PageScreenDoodad", "KeyboardDoodad", "NumpadDoodad", "CoinHolderDoodad" })
        {
            var item = protos.SpawnFromPrototype(id).Get<DoodadItemComponent>();
            Assert.Equal(id, item.Id);
            var fitted = protos.SpawnFromPrototype(item.Fits);
            Assert.True(fitted.Has<MachineControlComponent>() && (fitted.Has<DoodadOutputComponent>() || fitted.Has<KeyboardComponent>() || fitted.Has<CoinHolderComponent>()) || fitted.Has<MachineIndicatorComponent>(), item.Fits);
        }
    }

    [Fact]
    public void EveryStatusScreenHasAFace()
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        foreach (string id in new[] { "MachineConsoleScreen", "VendScreen", "CommScreen" })
        {
            var screen = protos.SpawnFromPrototype(id).Get<MachineIndicatorComponent>();
            Assert.Equal(IndicatorKind.Screen, screen.Kind);
            Assert.True(screen.Size is { X: > 0f, Y: > 0f, Z: > 0f }, id);
        }
    }
}
