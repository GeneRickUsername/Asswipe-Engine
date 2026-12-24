using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Network;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class MaterialReplicationTests
{
    [Fact]
    public void SlotColoursSurviveTheWire()
    {
        var world = World.Create();
        var slot = new MaterialSlot(SurfaceMaterial.Metal, new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1), dirt: 0.5f) { Ior = 1.5f };
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(
            world.Create(new MaterialComponent { Slots = new List<MaterialSlot> { slot } }), typeof(MaterialComponent), writer);

        var read = (MaterialComponent)EntityComponentHelper.ReadComponentBoxed(typeof(MaterialComponent), new NetDataReader(writer.CopyData()));

        Assert.Equal(slot, Assert.Single(read.Slots!));
        World.Destroy(world);
    }
}
