using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Machines are solid wherever they are put.</summary>
public sealed class MachineSolidTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void EveryMachineStopsALineFromAnySide(bool remembers)
    {
        string folder = Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities");
        foreach (string id in new[] { "MachineConsole", "PowerConsole", "ShipHelm", "GravityConsole", "CommConsole", "MachineShell", "VendingMachine", "ChipPrinter" })
        {
            using var world = Arch.Core.World.Create();
            var protos = new PrototypeManager(world, new Asswipe.Shared.Engine.ComponentRegistry());
            protos.LoadPrototypesFromDirectory(folder);
            var machine = protos.SpawnFromPrototype(id);
            var size = machine.Get<MachineComponent>().SolidSize;
            var query = new MapCollisionQuery(world, new BlockCatalog(_ => null)) { Remembers = remembers };
            foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            {
                Assert.True(query.RaycastWorld(new Vector3(0f, 0.75f, 0f) - way * 5f, way, 10f, out var hit), id);
                Assert.Equal(machine, hit.Surface);
                Assert.InRange(hit.Distance, 5f - MathF.Max(size.X, size.Z), 5f);
            }
        }
    }
}
