using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where someone stands to operate each machine in the game, and the way there (no physics or GPU).</summary>
public sealed class MachineStandTests
{
    private static Entity Spawn(World world, string id)
    {
        var protos = new PrototypeManager(world, new Asswipe.Shared.Engine.ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        var machine = protos.SpawnFromPrototype(id);
        ref var t = ref machine.Get<TransformComponent>();
        t.Position = new Vector3D<double>(7, 1, -3);
        t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.2f);
        var m = machine.Get<MachineComponent>();
        foreach (var control in m.Controls) protos.SpawnFromPrototype(control).Get<MachineControlComponent>().Machine = machine;
        foreach (var indicator in m.Indicators) protos.SpawnFromPrototype(indicator).Get<MachineIndicatorComponent>().Machine = machine;
        return machine;
    }

    /// <summary>A world point in the machine's own space.</summary>
    private static Vector3 Local(Entity machine, Vector3D<double> at)
    {
        var t = machine.Get<TransformComponent>();
        return Vector3.Transform((at - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
    }

    [Theory]
    [InlineData("MachineConsole"), InlineData("PowerConsole"), InlineData("ShipHelm"), InlineData("GravityConsole"), InlineData("CommConsole")]
    [InlineData("MachineShell"), InlineData("VendingMachine"), InlineData("ChipPrinter")]
    public void TheOperatorStandsInFrontOfTheControlsAndHidesNoneOfThem(string id)
    {
        using var world = World.Create();
        var machine = Spawn(world, id);
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var (spot, front) = MachineStand.Spot(world, machine);
        var at = Local(machine, spot);
        float before = at.Z - m.PickCenter.Z;
        Assert.InRange(before, 0.49f, 0.7f);
        Assert.True(at.Z >= m.SolidCenter.Z + m.SolidSize.Z / 2f + 0.3f, "room for the body");
        Assert.True(Vector3.Dot(front, Vector3.Transform(Vector3.UnitZ, t.Rotation)) > 0.999f);

        var panel = new List<Vector3>();
        world.Query(new QueryDescription().WithAll<MachineControlComponent>(), (ref MachineControlComponent c) => panel.Add(c.Pivot));
        world.Query(new QueryDescription().WithAll<MachineIndicatorComponent>(), (ref MachineIndicatorComponent i) => panel.Add(i.Pivot));
        var on = panel.Where(p => MathF.Abs(p.X - m.PickCenter.X) <= m.PanelHalfSize.X && MachineCursor.PanelPoint(in t, in m, p) is var q && MathF.Abs(q.Y) <= m.PanelHalfSize.Y).ToList();
        float middle = on.Count == 0 ? m.PickCenter.X : (on.Min(p => p.X) + on.Max(p => p.X)) / 2f;
        Assert.Equal(middle, at.X, 0.01f);

        // The head (a ball over the neck) is out of every line from the camera to a control.
        var neck = spot + new Vector3D<double>(0, 1.55, 0);
        var eye = MachineView.Frame(in t, in m, neck, Vector3.UnitY, 16f / 9f, null).Position;
        var head = neck + new Vector3D<double>(0, 0.13, 0);
        foreach (var p in on)
        {
            Vector3 to = (MachineControlGeometry.ToWorld(in t, p) - eye).ToFloat(), way = Vector3.Normalize(to), h = (head - eye).ToFloat();
            float along = Math.Clamp(Vector3.Dot(h, way), 0f, to.Length());
            Assert.True(Vector3.Distance(h, way * along) > 0.12f, $"the head hides {p}");
        }
    }

    [Theory, InlineData(0f, -3f), InlineData(-3f, -0.5f), InlineData(3f, 0f), InlineData(0.2f, 4f), InlineData(-1.7f, -1f), InlineData(0f, -0.95f)]
    [InlineData(1.8f, -0.6f, 1), InlineData(-1.8f, 0f, -1)]
    public void TheWayThereGoesRoundTheMachine(float x, float z, int avoid = 0)
    {
        using var world = World.Create();
        var machine = Spawn(world, "MachineConsole");
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var at = t.Position + Vector3.Transform(new Vector3(x, 0f, z), t.Rotation).ToDouble();
        float left = float.MaxValue;
        for (int i = 0; i < 400 && left > 0.05f; i++)
        {
            (var next, left) = MachineStand.Way(world, machine, at, avoid);
            Vector3 step = (next - at).ToFloat();
            at += (step * MathF.Min(1f, 0.04f / MathF.Max(step.Length(), 1e-4f))).ToDouble();
            var here = Local(machine, at) - m.SolidCenter;
            Assert.False(MathF.Abs(here.X) < m.SolidSize.X / 2f + 0.25f && MathF.Abs(here.Z) < m.SolidSize.Z / 2f + 0.25f, $"into the machine at {here}");
            if (here.Z > m.SolidSize.Z / 2f + 0.25f) Assert.True(here.X * avoid <= 0.3f, $"by the blocked side at {here}");
        }
        Assert.True(left <= 0.05f, $"{left} m short");
    }
}
