using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Mops, brooms, shovels and buckets: what they pick up, what they leave, and that floor and tools always add up.</summary>
public sealed class CleaningTests
{
    private const double Normal = 101.325;
    private const string Blood = "DeoxygenatedBlood", Crust = "DriedBlood";

    private static readonly CleaningToolComponent Mop = new(), Broom = new() { Kind = CleaningKind.Broom, Width = 0.45f, Thorough = 4f },
        Shovel = new() { Kind = CleaningKind.Scoop, Speed = 10f }, Pail = new() { Kind = CleaningKind.Scoop, Speed = 5f };

    private static FluidVesselComponent MopHead => new() { Capacity = 1.5f, TakesPowder = false };
    private static FluidVesselComponent Blade => new() { Capacity = 5f, TakesLiquid = false };
    private static FluidVesselComponent Bucket => new() { Capacity = 10f };

    /// <summary>A sealed room of 6 by 6 cells. Its floor is at y = 1.</summary>
    private sealed class Room
    {
        public readonly SpillMap Map;
        public readonly Cleaning Cleaning;
        public bool Pours;

        public Room()
        {
            var grid = Blocks.Grid(Blocks.Box(6, 3, 6));
            Map = new SpillMap(new GridGround(grid, Blocks.Catalog(), () => null, () => null, () => Normal), Blocks.Substances, new SpillRulesPrototype(),
                id => Blocks.Protos.TryIndex<FluidPrototype>(id));
            Cleaning = new Cleaning(Blocks.Substances, (point, normal) =>
            {
                var cell = BlockCell.At(point + (normal * 0.05f).ToDouble());
                return Blocks.Catalog().HoldsAir(grid, cell) ? new SpillPlace(Map, cell, (point - cell.ExactCorner).ToFloat(), normal) : null;
            });
        }

        public SpillPatch Spill(string fluid, double litres, float x = 3.5f, float z = 3.5f) =>
            Map.Drop(BlockCell.At(new Vector3(x, 1f, z)), new Vector3(x % 1f, 0f, z % 1f), Of(fluid, litres))!;

        public void Settle() { for (int i = 0; i < 3000 && Map.Step(); i++) { } }

        /// <summary>Draws a tool over the floor at 1.5 m/s, ten strokes a second, with everything flowing meanwhile.</summary>
        public bool Draw(in CleaningToolComponent tool, ref FluidVesselComponent vessel, Vector2 from, Vector2 to)
        {
            int parts = Math.Max(1, (int)MathF.Ceiling((to - from).Length() / 0.15f));
            bool moved = false;
            for (int i = 0; i < parts; i++)
            {
                Vector2 a = Vector2.Lerp(from, to, i / (float)parts), b = Vector2.Lerp(from, to, (i + 1f) / parts);
                moved |= Cleaning.Use(new CleaningStroke(new(a.X, 1f, a.Y), new(b.X, 1f, b.Y), Vector3.UnitY, 0.1f, i == 0), tool, ref vessel, ref Pours);
                Map.Step();
            }
            return moved;
        }

        public double Amount(string id) => Map.Patches.Sum(p => p.Holds[id]);
    }

    private static GasMix Of(string id, double litres)
    {
        var mix = new GasMix(Blocks.Substances);
        mix.Add(id, litres);
        return mix;
    }

    private static FluidVesselComponent With(FluidVesselComponent vessel, string id, double litres)
    {
        Vessels.Put(ref vessel, Of(id, litres), Blocks.Substances);
        return vessel;
    }

    [Fact]
    public void ABodysBloodTakesAboutFourTripsToTheBucket()
    {
        var room = new Room();
        room.Spill(Blood, 5);
        room.Settle();
        var mop = MopHead;
        var bucket = Bucket;
        int trips = 0, passes = 0;
        for (; passes < 400 && room.Map.Total > 0.1; passes++)
        {
            float z = 1.6f + passes % 14 * 0.28f;
            room.Draw(Mop, ref mop, new Vector2(1.5f, z), new Vector2(6.5f, z));
            Assert.Equal(5.0, room.Map.Total + mop.Total + bucket.Total, 1e-6);
            if (mop.Total < mop.Capacity * 0.95) continue;
            Assert.True(Vessels.Exchange(ref mop, ref bucket, Blocks.Substances));
            Assert.Equal(0.0, mop.Total);
            trips++;
        }
        Assert.InRange(room.Map.Total, 0.0, 0.1);
        Assert.InRange(trips, 3, 4); // and what is still in the mop
        Assert.InRange(passes, 14, 200);
    }

    [Fact]
    public void AFullMopSmearsADryFloorAndACleanOneDoesNot()
    {
        var room = new Room();
        var full = With(MopHead, Blood, 1.5);
        room.Draw(Mop, ref full, new Vector2(1.5f, 3.5f), new Vector2(6.5f, 3.5f));
        Assert.InRange(room.Map.Total, 0.05, 0.3);
        Assert.True(room.Map.Patches.Count >= 5);
        Assert.Equal(1.5, room.Map.Total + full.Total, 1e-9);

        room = new Room();
        var clean = MopHead;
        Assert.False(room.Draw(Mop, ref clean, new Vector2(1.5f, 3.5f), new Vector2(6.5f, 3.5f)));
        Assert.Empty(room.Map.Patches);
    }

    [Fact]
    public void AMopCleansAWallToo()
    {
        var room = new Room();
        room.Map.Add(new BlockCell(1, 2, 3), new Vector3(0f, 0.5f, 0.5f), Vector3.UnitX, Of(Blood, 0.3));
        var mop = MopHead;
        for (int i = 0; i < 20; i++)
            room.Cleaning.Use(new CleaningStroke(new(1f, 2.2f, 3.5f), new(1f, 2.8f, 3.5f), Vector3.UnitX, 0.2f, i == 0), Mop, ref mop, ref room.Pours);
        Assert.Equal(0.3, mop.Total + room.Map.Total, 1e-9);
        Assert.True(mop.Total > 0.25, $"{mop.Total:0.000} L");
    }

    [Fact]
    public void ABroomPushesPowderAlongAndAMopOnlyDragsSome()
    {
        var room = new Room();
        room.Spill(Crust, 0.5, 1.5f);
        FluidVesselComponent none = default;
        for (int i = 0; i < 6; i++) room.Draw(Broom, ref none, new Vector2(1.2f, 3.5f), new Vector2(6.2f, 3.5f));
        Assert.Equal(0.5, room.Map.Total, 1e-9);
        double swept = room.Map.Patches.Where(p => p.Cell.X >= 5).Sum(p => p.Holds.Total);
        Assert.True(swept > 0.4, $"{swept:0.000} L");

        room = new Room();
        room.Spill(Crust, 0.5, 1.5f);
        var mop = MopHead;
        room.Draw(Mop, ref mop, new Vector2(1.2f, 3.5f), new Vector2(6.2f, 3.5f));
        Assert.Equal(0.0, mop.Total);
        Assert.Equal(0.5, room.Map.Total, 1e-9);
        Assert.InRange(room.Map.Patches.Where(p => p.Cell.X >= 2).Sum(p => p.Holds.Total), 0.01, 0.45);
    }

    [Fact]
    public void AWetMopLiftsDriedBlood()
    {
        var room = new Room();
        room.Spill(Crust, 0.02);
        var mop = With(MopHead, "Water", 1.0);
        var reactions = new ReactionCatalog(Blocks.Protos, Blocks.Substances);
        for (int i = 0; i < 60; i++)
        {
            room.Draw(Mop, ref mop, new Vector2(3.1f, 3.5f), new Vector2(3.9f, 3.5f));
            foreach (var patch in room.Map.Patches.ToList())
            {
                Reactor.Step(new ReactivePatch(patch, null, Normal, Blocks.Substances, Normal), patch.Reacting, reactions, Normal, 0.5);
                room.Map.Touch(patch);
            }
        }
        Assert.True(mop.Litres.GetValueOrDefault(Blood) > 0.05, $"{mop.Litres.GetValueOrDefault(Blood):0.000} L of blood");
        Assert.InRange(room.Amount(Crust), 0.0, 0.01);
    }

    [Fact]
    public void AShovelPicksUpPowderAndTipsItOutElsewhere()
    {
        var room = new Room();
        room.Spill(Crust, 3);
        room.Spill(Blood, 0.2);
        var blade = Blade;
        var here = new Vector2(3.5f, 3.5f);
        for (int i = 0; i < 5; i++) room.Draw(Shovel, ref blade, here, here);
        Assert.Equal(3.0, blade.Total, 1e-6);
        Assert.Equal(0.2, room.Map.Total, 1e-6); // liquid runs off it
        room.Draw(Shovel, ref blade, new Vector2(5.5f, 5.5f), new Vector2(5.5f, 5.5f));
        Assert.Equal(1.0, room.Map.At(new BlockCell(5, 1, 5)).Sum(p => p.Holds.Total), 1e-6); // 10 L/s for 0.1 s

        var bucket = Bucket;
        Assert.True(Vessels.Exchange(ref blade, ref bucket, Blocks.Substances));
        Assert.Equal((0.0, 2.0), (blade.Total, Math.Round(bucket.Total, 6)));
    }

    [Fact]
    public void ABucketScoopsDeepLiquidButNotAFilm()
    {
        var room = new Room();
        room.Spill("Water", 1);
        var bucket = Bucket;
        var here = new Vector2(3.5f, 3.5f);
        Assert.False(room.Draw(Pail, ref bucket, here, here));
        room.Spill("Water", 1000);
        for (int i = 0; i < 30; i++) // held down
            room.Cleaning.Use(new CleaningStroke(new(3.5f, 1f, 3.5f), new(3.5f, 1f, 3.5f), Vector3.UnitY, 0.1f, i == 0), Pail, ref bucket, ref room.Pours);
        Assert.Equal(10.0, bucket.Total, 1e-6);
        Assert.Equal(1001.0, bucket.Total + room.Map.Total, 1e-6);
        // Full, it pours, even into the same pool.
        room.Draw(Pail, ref bucket, here, here);
        Assert.Equal(9.5, bucket.Total, 1e-6);
    }

    [Fact]
    public void AnExchangeMovesOnlyWhatFitsAndWhatTheOtherCanHold()
    {
        var mop = MopHead;
        var bucket = With(With(Bucket, "Water", 4), Crust, 1);
        Assert.True(Vessels.Exchange(ref mop, ref bucket, Blocks.Substances)); // dipped in
        Assert.Equal((1.5, 2.5, 1.0), (Math.Round(mop.Litres["Water"], 9), Math.Round(bucket.Litres["Water"], 9), bucket.Litres[Crust]));

        var nearlyFull = With(Bucket, "Water", 9);
        Assert.True(Vessels.Exchange(ref mop, ref nearlyFull, Blocks.Substances));
        Assert.Equal((0.5, 10.0), (Math.Round(mop.Total, 9), Math.Round(nearlyFull.Total, 9)));
        Assert.False(Vessels.Exchange(ref mop, ref nearlyFull, Blocks.Substances));

        var blade = Blade;
        Assert.False(Vessels.Exchange(ref mop, ref blade, Blocks.Substances));
        Assert.Equal(0.5, mop.Total, 1e-9);
    }

    [Fact]
    public void WhatIsInAToolAndEveryStrokeSurviveTheWire()
    {
        var world = World.Create();
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(world.Create(With(MopHead, Blood, 0.7)), typeof(FluidVesselComponent), writer, null);
        var vessel = (FluidVesselComponent)EntityComponentHelper.ReadComponentBoxed(typeof(FluidVesselComponent), new NetDataReader(writer.CopyData()), null);
        Assert.Equal((1.5f, false, 0.7), (vessel.Capacity, vessel.TakesPowder, vessel.Litres[Blood]));
        World.Destroy(world);

        writer = new NetDataWriter();
        new CleaningStrokeMessage { Tool = 9, From = new(6371000.002, 2, 3), To = new(4, 5, 6), Normal = Vector3.UnitZ, Starts = true }.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var stroke = new CleaningStrokeMessage();
        stroke.Deserialize(reader);
        Assert.Equal((9u, new Vector3D<double>(6371000.002, 2, 3), new Vector3D<double>(4, 5, 6), Vector3.UnitZ, true, 0), (stroke.Tool, stroke.From, stroke.To, stroke.Normal, stroke.Starts, reader.AvailableBytes));
    }
}
