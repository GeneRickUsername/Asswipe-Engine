using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Block grids on their own: cells, turning, merged boxes, ray casts and the wire.</summary>
public sealed class BlockGridTests
{
    private static BlockGrid RandomGrid(int seed, int count = 400)
    {
        var random = new Random(seed);
        var grid = new BlockGrid();
        string[] ids = ["Structure", "Structure", "Plate", "Window", "Door", "Ladder"];
        for (int i = 0; i < count; i++)
            grid[new BlockCell(random.Next(-10, 10), random.Next(-6, 6), random.Next(-10, 10))] =
                new Block(grid.TypeOf(ids[random.Next(ids.Length)]), (BlockSide)random.Next(6), random.Next(4) == 0);
        return grid;
    }

    [Fact]
    public void CellsAreKeptOnBothSidesOfTheOrigin()
    {
        var grid = new BlockGrid();
        var wall = new Block(grid.TypeOf("Plate"), BlockSide.West, true);
        BlockCell[] cells = [new(0, 0, 0), new(-1, -1, -1), new(-16, 15, 16), new(-17, 31, -33)];
        foreach (var cell in cells) grid[cell] = wall;
        Assert.All(cells, c => Assert.Equal(wall, grid[c]));
        Assert.Equal((4, BlockSide.West, true), (grid.BlockCount, wall.Facing, wall.Open));
        foreach (var cell in cells) grid[cell] = Block.Empty;
        Assert.Empty(grid.Chunks);
    }

    [Fact]
    public void TurningABlockIsARotationThatPutsItsBottomAgainstTheSide()
    {
        for (int f = 0; f < BlockSides.Count; f++)
        {
            var facing = (BlockSide)f;
            Assert.Equal(facing, BlockSide.Down.Turn(facing));
            Assert.Equal(6, Enumerable.Range(0, 6).Select(s => ((BlockSide)s).Turn(facing)).Distinct().Count());
            Vector3 x = BlockSides.Turn(Vector3.UnitX, facing), y = BlockSides.Turn(Vector3.UnitY, facing), z = BlockSides.Turn(Vector3.UnitZ, facing);
            Assert.Equal(z, Vector3.Cross(x, y)); // not mirrored
            if (f >= 2) Assert.Equal(Vector3.UnitY, z); // upright on a wall
        }
    }

    [Fact]
    public void EqualNeighboursBecomeOneBox()
    {
        var catalog = Blocks.Catalog();
        var floor = Blocks.Grid(Enumerable.Repeat(new string('#', 16), 16).ToArray());
        Assert.Single(BlockBoxes.Build(floor, floor.Chunks[0], catalog));

        // Plates join along their face, never through their thickness.
        var plates = new BlockGrid();
        for (int x = 0; x < 4; x++)
        for (int y = 0; y < 2; y++) plates[new BlockCell(x, y, 0)] = new Block(plates.TypeOf("Plate"), BlockSide.Down);
        var boxes = BlockBoxes.Build(plates, plates.Chunks[0], catalog);
        Assert.Equal(2, boxes.Count);
        Assert.All(boxes, b => Assert.True(Vector3.Distance(new Vector3(4, 0.1f, 1), b.Max - b.Min) < 0.001f, $"{b.Max - b.Min}"));
    }

    /// <summary>The server's walk through cells and the merged boxes the client collides with are the same world.</summary>
    [Fact]
    public void RaysHitTheSameThingAsTheMergedBoxes()
    {
        var catalog = Blocks.Catalog();
        int hits = 0;
        for (int seed = 0; seed < 4; seed++)
        {
            var grid = RandomGrid(seed);
            var boxes = grid.Chunks.SelectMany(c => BlockBoxes.Build(grid, c, catalog)).Where(b => b.Collide).ToList();
            var random = new Random(100 + seed);
            float R(float size) => (random.NextSingle() * 2 - 1) * size;
            for (int i = 0; i < 1000; i++)
            {
                var origin = new Vector3(R(25), R(15), R(25));
                // A ray that starts in a block is not a question the game asks.
                if (boxes.Any(b => Vector3.Clamp(origin, b.Min, b.Max) == origin)) continue;
                var dir = Vector3.Normalize(i % 10 == 0 ? BlockSides.Normal((BlockSide)random.Next(6)) : new Vector3(R(10), R(6), R(10)) - origin);
                float expected = float.PositiveInfinity;
                foreach (var b in boxes)
                    if (MapMath.RayBox(origin, dir, (b.Min + b.Max) / 2, Quaternion.Identity, (b.Max - b.Min) / 2, 60f, out float d, out _)) expected = MathF.Min(expected, d);
                bool hit = BlockRay.Cast(grid, catalog, origin, dir, 60f, out float distance, out _, out var cell);
                Assert.True(hit == float.IsFinite(expected), $"seed {seed} ray {i}: {hit}, expected {expected}");
                if (!hit) continue;
                hits++;
                Assert.Equal(expected, distance, 0.001f);
                Assert.False(grid[cell].IsEmpty);
            }
        }
        Assert.True(hits > 1000, $"{hits} hits");
    }

    [Fact]
    public void AGridSurvivesTheWireInFarLessThanItsCells()
    {
        var world = World.Create();
        var grid = Blocks.Grid(Blocks.Box(12, 5, 9));
        var writer = new NetDataWriter();
        EntityComponentHelper.SerializeComponentDynamic(world.Create(new BlockGridComponent { Grid = grid }), typeof(BlockGridComponent), writer);
        var reader = new NetDataReader(writer.CopyData());
        var read = ((BlockGridComponent)EntityComponentHelper.ReadComponentBoxed(typeof(BlockGridComponent), reader)).Grid;

        Assert.Equal(0, reader.AvailableBytes);
        Assert.Equal(grid.BlockCount, read.BlockCount);
        for (int x = -1; x < 14; x++)
        for (int y = -1; y < 7; y++)
        for (int z = -1; z < 11; z++)
            Assert.Equal((grid.IdOf(grid[new(x, y, z)]), grid[new(x, y, z)]), (read.IdOf(read[new(x, y, z)]), read[new(x, y, z)]));
        Assert.True(writer.Length < BlockChunk.CellCount * 2 / 4, $"{writer.Length} bytes");
        World.Destroy(world);

        var asked = new DoorUseMessage { GridNetId = 9, Cell = new BlockCell(-4, 2, 70000), Open = true };
        var door = new NetDataWriter();
        asked.Serialize(door);
        var heard = new DoorUseMessage();
        heard.Deserialize(new NetDataReader(door.CopyData()));
        Assert.Equal(asked, heard);

        var sent = new BlockChangedMessage { GridNetId = 9, X = -4, Y = 2, Z = 70000, Block = "Door", Facing = 3, Open = true };
        writer.Reset();
        sent.Serialize(writer);
        var got = new BlockChangedMessage();
        got.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal(sent, got);
    }
}
