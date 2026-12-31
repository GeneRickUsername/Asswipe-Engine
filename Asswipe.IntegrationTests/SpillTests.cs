using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What is spilled: where it goes, that none of it is lost, and how it dries.</summary>
public sealed class SpillTests
{
    private const double Normal = 101.325;
    private const string Blood = "DeoxygenatedBlood";
    private static readonly Vector3 Middle = new(0.5f, 0f, 0.5f);

    private sealed class Place
    {
        public readonly BlockGrid Grid;
        public readonly AirMap Air;
        public readonly PatchMap Heat;
        public readonly SpillMap Map;

        public Place(string[][] floors, double temperature = 20, double pressure = Normal)
        {
            Grid = Blocks.Grid(floors);
            Air = new AirMap(Grid, Blocks.Catalog(), v => GasMix.Filling(Blocks.Substances, v, Blocks.Air.Breathable, pressure, Normal, temperature));
            Heat = new PatchMap(Grid, Blocks.Catalog(), Air, temperature, 2);
            Map = new SpillMap(new GridGround(Grid, Blocks.Catalog(), () => Air, () => Heat, () => pressure), Blocks.Substances, new SpillRulesPrototype(), Kind);
        }

        public void Settle(int steps = 3000)
        {
            int left = steps;
            while (left-- > 0 && Map.Step()) { }
            Assert.True(left > 0, "it never settles");
        }

        public void Dry(int seconds)
        {
            for (int i = 0; i < seconds; i++) Drying.Step(Map, Blocks.Substances, Kind, Normal, 1.0);
        }

        /// <summary>kg of water in any form.</summary>
        public double Water => Map.Patches.Sum(p => p.Holds["Water"] + p.Holds["Ice"] * 0.917) + Air.Zones.Sum(z => z.Gas["WaterVapor"] * 0.000762);
    }

    private static FluidPrototype? Kind(string id) => Blocks.Protos.TryIndex<FluidPrototype>(id);
    private static GasMix Of(string id, double litres, double temperature = 20)
    {
        var mix = new GasMix(Blocks.Substances, temperature);
        mix.Add(id, litres);
        return mix;
    }

    [Fact]
    public void ABodysBloodCoversFiveCells()
    {
        var place = new Place(Blocks.Box(9, 2, 9));
        place.Map.Drop(new BlockCell(5, 2, 5), Middle, Of(Blood, 5));
        place.Settle();
        Assert.Equal(5.0, place.Map.Total, 1e-6);
        Assert.Equal(5, place.Map.Patches.Count);
        Assert.All(place.Map.Patches, p => Assert.Equal(1, p.Cell.Y));
        Assert.Equal(3.0, place.Map.At(new BlockCell(5, 1, 5))[0].Holds.Total, 0.1);
    }

    [Fact]
    public void AFloodLevelsOutAndSettles()
    {
        var place = new Place(Blocks.Box(10, 3, 10));
        place.Map.Drop(new BlockCell(1, 2, 1), Middle, Of("Water", 1000));
        place.Settle();
        Assert.Equal(1000.0, place.Map.Total, 1e-6);
        Assert.Equal(100, place.Map.Patches.Count);
        Assert.All(place.Map.Patches, p => Assert.InRange(p.Holds.Total, 8.0, 12.0)); // 1 cm deep everywhere
    }

    [Fact]
    public void MoreThanFillsTheFloorRisesAndNothingLeaksOut()
    {
        var place = new Place(Blocks.Box(2, 3, 2));
        for (int i = 0; i < 6; i++) place.Map.Drop(new BlockCell(1, 3, 1), Middle, Of("Water", 1000));
        place.Settle();
        Assert.Equal((6000.0, 0.0), (Math.Round(place.Map.Total, 6), place.Map.Lost));
        for (int x = 1; x <= 2; x++)
        for (int z = 1; z <= 2; z++)
            Assert.Equal(2.5, place.Map.Level(place.Map.At(new BlockCell(x, 1, z))[0]), 0.02); // 1 m under it, 1.5 m deep
        Assert.NotNull(place.Map.Over(new Vector3(1.5f, 2.2f, 1.5f)));
        Assert.Null(place.Map.Over(new Vector3(1.5f, 2.8f, 1.5f)));
    }

    [Fact]
    public void ItFallsThroughAHoleAndPoolsBelow()
    {
        string full = "#####", hole = "##.##", ring = "#...#";
        var place = new Place([[full, full, full, full, full], [full, ring, ring, ring, full], [full, full, hole, full, full], [full, ring, ring, ring, full], [full, full, full, full, full]]);
        place.Map.Drop(new BlockCell(1, 3, 1), Middle, Of("Water", 100));
        place.Settle();
        Assert.Equal(100.0, place.Map.Total, 1e-6);
        double above = place.Map.Patches.Where(p => p.Cell.Y == 3).Sum(p => p.Holds.Total);
        Assert.InRange(above, 5.0, 8 * 1.5 + 0.5); // only the film stays up there
        Assert.Equal(100.0 - above, place.Map.Patches.Where(p => p.Cell.Y == 1).Sum(p => p.Holds.Total), 1e-6);
    }

    [Fact]
    public void AWallKeepsAThinFilmAndTheRestRunsDown()
    {
        var place = new Place(Blocks.Box(3, 3, 3));
        place.Map.Add(new BlockCell(1, 3, 2), new Vector3(0f, 0.5f, 0.5f), Vector3.UnitX, Of(Blood, 2));
        place.Settle();
        var wall = Assert.Single(place.Map.At(new BlockCell(1, 3, 2)));
        Assert.Equal(0.6, wall.Holds.Total, 1e-3);
        Assert.Equal(1.4, Assert.Single(place.Map.At(new BlockCell(1, 1, 2))).Holds.Total, 1e-3);
    }

    [Fact]
    public void PatchesMergeOnlyWhenTheyLieInOnePlane()
    {
        var place = new Place(Blocks.Box(3, 3, 3));
        var corner = new BlockCell(1, 1, 1);
        place.Map.Add(corner, Middle, Vector3.UnitY, Of(Blood, 0.1));
        place.Map.Add(corner, new Vector3(0.55f, 0.03f, 0.5f), Vector3.Normalize(new Vector3(0.3f, 1f, 0f)), Of(Blood, 0.1));
        Assert.Single(place.Map.Patches);
        place.Map.Add(corner, new Vector3(0f, 0.5f, 0.5f), Vector3.UnitX, Of(Blood, 0.1));
        place.Map.Add(corner, new Vector3(0.5f, 0.6f, 0.5f), Vector3.UnitY, Of(Blood, 0.1)); // a shelf over the floor
        Assert.Equal(3, place.Map.Patches.Count);
    }

    [Fact]
    public void ANewBlockPushesLiquidOutAndALostFloorLetsItFall()
    {
        var place = new Place(Blocks.Box(3, 3, 3));
        var at = new BlockCell(2, 1, 2);
        place.Map.Add(at, Middle, Vector3.UnitY, Of("Water", 1));
        place.Grid[at] = new Block(place.Grid.TypeOf("Structure"), BlockSide.Down);
        place.Map.Changed(at);
        place.Settle();
        Assert.Equal(1.0, place.Map.Total, 1e-6);
        Assert.Empty(place.Map.At(at));
        var under = Assert.Single(place.Map.Patches).Cell;
        place.Grid[under.Next(BlockSide.Down)] = default;
        place.Map.Changed(under.Next(BlockSide.Down));
        place.Settle();
        Assert.Equal((0.0, 1.0), (place.Map.Total, Math.Round(place.Map.Lost, 6))); // out into space
    }

    [Fact]
    public void AFilmOfWaterDriesInMinutesIntoTheAir()
    {
        var place = new Place(Blocks.Box(5, 4, 5));
        place.Map.Add(new BlockCell(3, 1, 3), Middle, Vector3.UnitY, Of("Water", 0.5));
        double water = place.Water;
        place.Dry(60);
        Assert.InRange(place.Map.Total, 0.1, 0.45);
        place.Dry(840);
        Assert.Empty(place.Map.Patches);
        Assert.Equal(water, place.Water, 1e-6);
        Assert.True(place.Air.Zones.Sum(z => z.Gas["WaterVapor"]) > 600);
    }

    [Fact]
    public void DampAirStopsTheDryingAndCoolingTurnsItBack()
    {
        var place = new Place(Blocks.Box(5, 4, 5)); 
        for (int x = 1; x <= 5; x++) place.Map.Add(new BlockCell(x, 1, 3), Middle, Vector3.UnitY, Of("Water", 1.4));
        place.Dry(3000);
        double left = place.Map.Total;
        Assert.InRange(left, 5.5, 5.9); // the zones over the puddles hold 80 m3
        double water = place.Water;
        var zone = place.Air.ZoneAt(new BlockCell(3, 1, 3))!;
        zone.Gas.Temperature = 5;
        Assert.True(Drying.TooDamp(zone, Blocks.Substances, Normal));
        Drying.Condense(place.Map, zone, Blocks.Substances, Normal);
        Assert.False(Drying.TooDamp(zone, Blocks.Substances, Normal));
        Assert.True(place.Map.Total > left + 0.5);
        Assert.Equal(water, place.Water, 1e-6);
    }

    [Fact]
    public void BloodLeavesACrust()
    {
        var place = new Place(Blocks.Box(5, 4, 5));
        place.Map.Add(new BlockCell(3, 1, 3), Middle, Vector3.UnitY, Of(Blood, 0.5));
        place.Dry(1200);
        var patch = Assert.Single(place.Map.Patches);
        Assert.Equal(["DriedBlood"], patch.Holds.Litres.Keys);
        Assert.Equal(0.5 * 1.06 * 0.2, patch.Holds["DriedBlood"] * 1.3, 1e-6);
        Assert.Equal(0.5 * 1.06, patch.Holds["DriedBlood"] * 1.3 + place.Water, 1e-6);
    }

    [Fact]
    public void InVacuumItBoilsAwayAtOnce()
    {
        var place = new Place(Blocks.Box(5, 4, 5), pressure: 0);
        place.Map.Add(new BlockCell(3, 1, 3), Middle, Vector3.UnitY, Of("Water", 0.5));
        place.Dry(10);
        Assert.Empty(place.Map.Patches);
    }

    [Fact]
    public void ACoveringOfWaterFreezesOnAColdFloor()
    {
        var place = new Place(Blocks.Box(3, 3, 3), temperature: -30);
        place.Map.Add(new BlockCell(2, 1, 2), Middle, Vector3.UnitY, Of("Water", 0.5));
        place.Dry(200);
        var patch = Assert.Single(place.Map.Patches);
        Assert.True(patch.Holds["Ice"] > 0.4 && patch.Holds["Water"] < 0.05, $"{patch.Holds["Ice"]} ice, {patch.Holds["Water"]} water");
    }

    [Fact]
    public void PuddlesReact()
    {
        var place = new Place(Blocks.Box(3, 3, 3));
        var patch = place.Map.Add(new BlockCell(2, 1, 2), Middle, Vector3.UnitY, Of("HydrochloricAcid", 0.1))!;
        patch.Holds.Add("Water", 1);
        var reactions = new ReactionCatalog(Blocks.Protos, Blocks.Substances);
        for (int i = 0; i < 20; i++) Reactor.Step(new ReactivePatch(patch, null, Normal, Blocks.Substances, Normal), patch.Reacting, reactions, Normal, 0.5);
        Assert.True(patch.Holds["GastricAcid"] > 0);
    }

    [Fact]
    public void ClientsHearOnlyOfWhatChangedVisibly()
    {
        var place = new Place(Blocks.Box(3, 3, 3));
        var patch = place.Map.Add(new BlockCell(2, 1, 2), Middle, Vector3.UnitY, Of(Blood, 1))!;
        Assert.Equal([patch], place.Map.TakeChanges().Changed);
        place.Map.Add(patch.Cell, Middle, Vector3.UnitY, Of(Blood, 0.05));
        Assert.Empty(place.Map.TakeChanges().Changed);
        place.Map.Add(patch.Cell, Middle, Vector3.UnitY, Of(Blood, 0.1));
        Assert.Equal([patch], place.Map.TakeChanges().Changed);
        place.Map.TakeLiquid(patch, 10);
        place.Map.Touch(patch);
        Assert.Equal([patch.Id], place.Map.TakeChanges().Gone);
    }

    [Fact]
    public void ABodyCanNotSpillMoreThanItHolds()
    {
        var budget = new SpillBudget(default, 5f);
        Assert.Equal((3f, 2f, 0f), (budget.Take(3f), budget.Take(100f), budget.Take(1f)));
        budget.Refill(0.5f);
        Assert.Equal(0.5f, budget.Take(1f));
        budget.Refill(100f);
        Assert.Equal((5f, 0f, 0f), (budget.Left, budget.Take(float.NaN), budget.Take(-1f)));
    }

    [Fact]
    public void PatchesAndDropsArriveAsTheyWereSent()
    {
        var writer = new NetDataWriter();
        var wall = new SpillLook(3, new BlockCell(-4, 2, 9), new Vector3(0f, 0.5f, 1f), Vector3.UnitX, [(Blood, 0.5f), ("Water", 0.1f)]);
        new SpillMessage { GridNetId = 7, All = true, Patches = [wall, new SpillLook(4, default, default, Vector3.UnitY, [])] }.Serialize(writer);
        new BodySpillMessage { BodyNetId = 9, Drops = [(new Vector3D<double>(6371000.002, 2, 3), Vector3.UnitZ, Blood, 0.2f)] }.Serialize(writer);
        var reader = new NetDataReader(writer.CopyData());
        var spills = new SpillMessage();
        spills.Deserialize(reader);
        var drops = new BodySpillMessage();
        drops.Deserialize(reader);
        Assert.Equal(0, reader.AvailableBytes);
        Assert.Equal((7u, true, 2), (spills.GridNetId, spills.All, spills.Patches.Length));
        Assert.Equal((wall.Id, wall.Cell, wall.Normal), (spills.Patches[0].Id, spills.Patches[0].Cell, spills.Patches[0].Normal));
        Assert.Equal(0.5f, spills.Patches[0].At.Y, 0.01f);
        Assert.Equal(wall.Holds, spills.Patches[0].Holds);
        Assert.Empty(spills.Patches[1].Holds);
        Assert.Equal((9u, (new Vector3D<double>(6371000.002, 2, 3), Vector3.UnitZ, Blood, 0.2f)), (drops.BodyNetId, Assert.Single(drops.Drops)));
    }
}
