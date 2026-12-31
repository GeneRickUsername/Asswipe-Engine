using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Network;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class ReplicationTests
{
    private static T RoundTrip<T>(World world, T component, NetworkEntityReferences? from = null, NetworkEntityReferences? to = null) where T : struct
    {
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(world.Create(component), typeof(T), writer, from);
        var reader = new NetDataReader(writer.CopyData());
        var read = (T)EntityComponentHelper.ReadComponentBoxed(typeof(T), reader, to);
        Assert.Equal(0, reader.AvailableBytes);
        return read;
    }

    [Fact]
    public void EntitiesAreSentByNetworkId()
    {
        var world = World.Create();
        Entity server = world.Create(), client = world.Create();
        var ours = new NetworkEntityRegistry();
        var theirs = new NetworkEntityRegistry();
        ours.Register(server, new NetEntity(7));
        var to = new NetworkEntityReferences(theirs);

        var early = RoundTrip(world, new ParentComponent { Parent = server }, new NetworkEntityReferences(ours), to);
        Assert.Equal(Entity.Null, early.Parent);
        Assert.Equal(7u, Assert.Single(to.Missing));

        theirs.Register(client, new NetEntity(7));
        Assert.Equal(client, RoundTrip(world, new ParentComponent { Parent = server }, new NetworkEntityReferences(ours), to).Parent);
        World.Destroy(world);
    }

    [Fact]
    public void SlotsArraysDefinitionsAndSkillsSurviveTheWire()
    {
        var world = World.Create();
        var slot = new ContainerSlot { Name = "Scabbard", Position = new Vector3(1, 2, 3), Accepts = ["Blade"], OneHandedOnly = false };
        var read = Assert.Single(RoundTrip(world, new ContainerComponent { Slots = [slot] }).Slots);
        Assert.Equal(("Scabbard", new Vector3(1, 2, 3), false), (read.Name, read.Position, read.OneHandedOnly));
        Assert.Equal(["Blade"], read.Accepts);

        Assert.Equal(["hand.L", "hand.R"], RoundTrip(world, new HandRigComponent { Bones = ["hand.L", "hand.R"] }).Bones);

        var body = RoundTrip(world, new BodyComponent { Organs = [new OrganDefinition { Id = "heart", MaxHealth = 12f }] });
        Assert.Equal(("heart", 12f), (Assert.Single(body.Organs).Id, body.Organs[0].MaxHealth));
        Assert.Null(body.OrganEntities);

        var skills = new SkillsComponent();
        skills.Skills["Pickpocket"] = 37;
        Assert.Equal(37, RoundTrip(world, skills).MasteryOf("Pickpocket"));
        World.Destroy(world);
    }

    [Fact]
    public void ReliableChangesAndRemovalsReplaceEachOther()
    {
        var world = World.Create();
        var entity = world.Create(new FloorItemComponent());
        var dirty = new NetworkDirtyManager { IsServer = true };
        dirty.MarkDirtyReliable<FloorItemComponent>(entity);
        dirty.MarkRemoved<FloorItemComponent>(entity);
        Assert.Empty(dirty.ReliableOf(entity));
        Assert.Single(dirty.RemovedOf(entity));
        dirty.MarkDirtyReliable<FloorItemComponent>(entity);
        Assert.Single(dirty.ReliableOf(entity));
        Assert.Empty(dirty.RemovedOf(entity));
        World.Destroy(world);
    }

    [Fact]
    public void ClientAndServerRollTheSameNumbers()
    {
        var clock = new NetworkClock();
        var server = TimeSpan.FromHours(3);
        clock.Synchronize(TimeSpan.Zero, TimeSpan.FromMilliseconds(80), server);
        Assert.InRange(clock.Now, server - TimeSpan.FromMilliseconds(60), server + TimeSpan.FromSeconds(5));

        var stamped = NetworkClock.FromStep(NetworkClock.ToStep(server));
        Assert.Equal(NetworkClock.ToStep(server), NetworkClock.ToStep(stamped));
        var here = SharedRolls.For(99u, stamped, 1u, 2u, RollPurpose.Pickpocket);
        var there = SharedRolls.For(99u, stamped, 1u, 2u, RollPurpose.Pickpocket);
        Assert.Equal(here.NextUInt(), there.NextUInt());
        Assert.NotEqual(here.Seed, SharedRolls.For(99u, stamped, 1u, 2u, RollPurpose.ContestedGrab).Seed);
        Assert.NotEqual(here.Seed, SharedRolls.For(99u, stamped + TimeSpan.FromSeconds(1), 1u, 2u, RollPurpose.Pickpocket).Seed);

        var trip = TimeSpan.FromMilliseconds(100);
        Assert.True(NetworkClock.Plausible(server - trip, server, trip));
        Assert.False(NetworkClock.Plausible(server + TimeSpan.FromSeconds(1), server, trip));
        Assert.False(NetworkClock.Plausible(server - TimeSpan.FromSeconds(1), server, trip));
    }
}
