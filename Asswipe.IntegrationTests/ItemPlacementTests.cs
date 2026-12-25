using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network.Messages;
using LiteNetLib.Utils;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the server lets a character do with an item, and who gets one two characters want.</summary>
public sealed class ItemPlacementTests : IDisposable
{
    private readonly World _world = World.Create();
    public void Dispose() => World.Destroy(_world);

    private Entity Body(double x = 0) => _world.Create(new TransformComponent { Position = new Vector3D<double>(x, 0, 0) },
        new HandRigComponent { Bones = ["hand.L", "hand.R"], Left = ["hand.L"] });

    private Entity Item(ItemPlacementComponent at, double x = 0) =>
        _world.Create(new TransformComponent { Position = new Vector3D<double>(x, 0, 0) }, new ItemComponent(), at);

    private static ItemPlacementComponent Floor => new() { Kind = PlacementKind.Floor };
    private static ItemPlacementComponent Hand(Entity body, uint hands) => new() { Kind = PlacementKind.Hand, Holder = body, Hands = hands };

    private bool Allowed(Entity actor, Entity item, ItemPlacementComponent to, int hands = 1, Entity? drawn = null) =>
        ItemPlacements.Allowed(_world, actor, item, to, hands, drawn ?? Entity.Null, out _);

    [Fact]
    public void AGrabNeedsReachAndFreeHands()
    {
        var actor = Body();
        var near = Item(Floor, 1);
        Assert.Equal(1, ItemPlacements.ActiveHand(actor)); // the right one
        Assert.True(Allowed(actor, near, Hand(actor, 0b10)));
        Assert.False(Allowed(actor, near, Hand(actor, 0b100))); // no third hand
        Assert.False(Allowed(actor, near, Hand(actor, 0b10), hands: 2));
        Assert.True(Allowed(actor, near, Hand(actor, 0b11), hands: 2));
        Assert.False(Allowed(actor, Item(Floor, 10), Hand(actor, 0b10)));

        Item(Hand(actor, 0b10));
        Assert.False(Allowed(actor, near, Hand(actor, 0b10)));
        Assert.True(Allowed(actor, near, Hand(actor, 0b01)));
    }

    [Fact]
    public void OnlyWhatIsInHandGoesDownOrAway()
    {
        var actor = Body();
        var held = Item(Hand(actor, 0b10));
        var bag = _world.Create(new TransformComponent(), new InventoryGridComponent { Width = 2, Height = 1 },
            new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = actor });
        var stored = Item(new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag });
        Assert.Equal(actor, ItemPlacements.Carrier(stored));

        Assert.True(Allowed(actor, held, Floor));
        Assert.False(Allowed(actor, stored, Floor));
        Assert.False(Allowed(Body(1), held, Floor));
        Assert.False(Allowed(actor, held, Floor with { Position = new Vector3D<double>(double.NaN, 0, 0) }));
        Assert.False(Allowed(actor, held, new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag, X = 0 })); // taken
        Assert.True(Allowed(actor, held, new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag, X = 1 }));
        Assert.False(Allowed(actor, held, new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag, X = 2 }));
    }

    [Fact]
    public void ASlotHoldsOneItemUnlessTheyTradePlaces()
    {
        var actor = Body();
        var belt = _world.Create(new TransformComponent(), new ContainerComponent { Slots = [new ContainerSlot { Name = "Scabbard" }] },
            new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = actor });
        var held = Item(Hand(actor, 0b10));
        var into = new ItemPlacementComponent { Kind = PlacementKind.Slot, Holder = belt, Slot = "Scabbard" };
        Assert.True(Allowed(actor, held, into));
        Assert.False(Allowed(actor, held, into with { Slot = "Pouch" }));

        var sword = Item(into);
        Assert.False(Allowed(actor, held, into));
        Assert.True(Allowed(actor, held, into, drawn: sword));
        Assert.True(Allowed(actor, belt, Hand(actor, 0b01))); // your own belt comes off with what is on it
        var thief = Body(1);
        Assert.False(Allowed(thief, belt, Hand(thief, 0b01))); // someone else's only empty
    }

    [Fact]
    public void ABeltOnTheFloorCanBeFilledAndABeltInHandPutOn()
    {
        var actor = Body();
        actor.Add(new ArmorSocketsComponent { Sockets = [new ArmorSocket { Name = "Waist" }] });
        Entity Belt(ItemPlacementComponent at, double x = 0)
        {
            var belt = Item(at, x);
            belt.Add(new ArmorPieceComponent { Socket = "Waist" }, new ContainerComponent { Slots = [new ContainerSlot { Name = "Loop" }] });
            return belt;
        }
        var held = Item(Hand(actor, 0b10));
        ItemPlacementComponent In(Entity belt) => new() { Kind = PlacementKind.Slot, Holder = belt, Slot = "Loop" };
        Assert.True(Allowed(actor, held, In(Belt(Floor, 1))));
        Assert.False(Allowed(actor, held, In(Belt(Floor, 10))));
        Assert.False(Allowed(actor, held, In(Belt(Hand(Body(1), 0b10)))));

        var carried = Belt(Hand(actor, 0b01));
        ItemPlacementComponent on = new() { Kind = PlacementKind.Worn, Holder = actor, Slot = "Waist" };
        Assert.True(Allowed(actor, carried, on));
        Assert.False(Allowed(actor, carried, on with { Slot = "Head" }));
        Assert.False(Allowed(actor, held, on));
        Belt(on);
        Assert.False(Allowed(actor, carried, on)); // one is worn there already
    }

    [Fact]
    public void AToolLoopTakesToolsThatFit()
    {
        var loop = new ContainerSlot { Accepts = ["Tool"], MaxSize = ItemSize.Medium };
        Entity Thing(ItemSize size) => _world.Create(new ItemComponent { Size = size });
        Entity Tool(ItemSize size) => _world.Create(new ItemComponent { Size = size }, new ToolComponent());
        Assert.True(loop.Takes(Tool(ItemSize.Medium), null));
        Assert.False(loop.Takes(Tool(ItemSize.Large), null));
        Assert.False(loop.Takes(Thing(ItemSize.Small), null));
        Assert.True(loop.Takes(_world.Create(new ItemComponent(), new BoardToolComponent()), null));
    }

    [Fact]
    public void BothSidesRollTheSameContests()
    {
        Entity first = Body(), second = Body(1);
        var at = TimeSpan.FromSeconds(12.5);
        for (uint item = 1; item < 50; item++)
        {
            SharedRandom client = SharedRolls.For(77, at, 3, item, RollPurpose.Pickpocket), server = SharedRolls.For(77, at, 3, item, RollPurpose.Pickpocket);
            bool taken = ItemContests.Pickpocket(ref client, first, second, true, out int thief, out int owner);
            Assert.Equal(taken, ItemContests.Pickpocket(ref server, first, second, true, out int thief2, out int owner2));
            Assert.Equal((thief, owner), (thief2, owner2));
            Assert.Equal(thief > owner, taken);

            client = SharedRolls.For(77, at, 3, item, RollPurpose.Pickpocket);
            ItemContests.Pickpocket(ref client, first, second, false, out int same, out int plain);
            Assert.Equal((thief, owner - ItemContests.ActiveHandBonus), (same, plain)); // the bonus is the owner's

            SharedRandom a = SharedRolls.For(77, at, 3, item, RollPurpose.ContestedGrab), b = SharedRolls.For(77, at, 3, item, RollPurpose.ContestedGrab);
            var grab = ItemContests.Grab(ref a, second, first);
            Assert.Equal(grab, ItemContests.Grab(ref b, second, first));
            Assert.Equal(grab.ActorRoll > grab.DefenderRoll, grab.ActorWins); // a tie stays with the first
        }
    }

    [Fact]
    public void AnItemActionSurvivesTheWire()
    {
        var sent = new ItemActionMessage
        {
            Sequence = 4, Item = 9, From = 2, At = TimeSpan.FromSeconds(3), Kind = PlacementKind.Slot, Holder = 5, Slot = "Scabbard",
            Hands = 0b10, X = 1, Y = 2, Position = new(1.5, 2.5, -3.5), Rest = new(1.5, 0.25, -3.5), Up = System.Numerics.Vector3.UnitY, Drawn = 8
        };
        var writer = new NetDataWriter();
        sent.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = new ItemActionMessage();
        read.Deserialize(reader);
        Assert.Equal(sent, read);
        Assert.Equal(0, reader.AvailableBytes);
    }
}
