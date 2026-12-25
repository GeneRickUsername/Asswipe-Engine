using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>What the blocks of a car add up to, in the coordinates of its grid.</summary>
public sealed class CarLayout
{
    /// <param name="At">The middle of its block.</param>
    /// <param name="Axis">The way it turns about, out from the car.</param>
    /// <param name="Driven">An engine turns it.</param>
    public readonly record struct Wheel(BlockCell Cell, Vector3 At, Vector3 Axis, bool Sprung, bool Driven, bool Steers);

    /// <summary>A tread, a leg or a hover pad.</summary>
    /// <param name="Axis">For a tread the way its rollers turn about, out from the car. For the others the way out from what they hang on, or none.</param>
    /// <param name="Driven">An engine turns it. Only for treads.</param>
    public readonly record struct Runner(BlockCell Cell, CarPart Part, Vector3 At, Vector3 Axis, bool Driven);

    public float Mass { get; private init; }
    /// <summary>Its centre of mass.</summary>
    public Vector3 Center { get; private init; }
    /// <summary>Turns a push into how fast it starts to turn, about its centre of mass (1/(kg m^2)).</summary>
    public Matrix4x4 InverseInertia { get; private init; }
    public IReadOnlyList<Wheel> Wheels { get; private init; } = [];
    public IReadOnlyList<Runner> Gear { get; private init; } = [];
    public int TankCount { get; private init; }
    public int Engines { get; private init; }
    public int DrivenWheels { get; private init; }
    public int DrivenTreads { get; private init; }
    /// <summary>The way it drives.</summary>
    public BlockSide Forward { get; private init; }
    /// <summary>The box round all its blocks.</summary>
    public Vector3 Min { get; private init; }
    public Vector3 Max { get; private init; }
    /// <summary>What is solid of each of its blocks but the wheels.</summary>
    public IReadOnlyList<(Vector3 Min, Vector3 Max)> Boxes { get; private init; } = [];
    /// <summary>Points round its body that can hit something.</summary>
    public IReadOnlyList<Vector3> Corners { get; private init; } = [];

    /// <summary>The block each of those points belongs to: that is what a hit there harms.</summary>
    public IReadOnlyList<BlockCell> CornerCells { get; private init; } = [];

    /// <summary>No post thicker than this (m) fits between two points of a side, on a car that isn't very big.</summary>
    private const float Apart = 0.5f;
    private const int MostAlong = 12;

    /// <summary>One solid box that weighs the same everywhere, such as something that came off a car. It has nothing to drive with.</summary>
    /// <param name="points">What of it can hit something.</param>
    public static CarLayout Lump(float mass, Vector3 center, Vector3 size, IReadOnlyList<Vector3> points)
    {
        Vector3 square = size * size, heavy = new Vector3(square.Y + square.Z, square.X + square.Z, square.X + square.Y) * (mass / 12f);
        return new CarLayout
        {
            Mass = mass, Center = center, InverseInertia = Matrix4x4.CreateScale(Vector3.One / heavy), Forward = BlockSide.North,
            Min = center - size * 0.5f, Max = center + size * 0.5f, Corners = points,
        };
    }

    /// <summary>Feet this little (m) under the top of a block still stand on it, and that many blocks under them is as far as anyone aboard is up.</summary>
    private const float Sole = 0.1f;
    private const int MostOver = 6;

    /// <summary>Whether someone is over a block, or in the cage of one, and not on the ground beside or under the car.</summary>
    /// <param name="feet">In the grid.</param>
    /// <param name="beside">How far (m) past the edge of a block they still stand on it.</param>
    public static bool Carries(BlockGrid grid, Vector3 feet, float beside)
    {
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
        {
            var cell = BlockCell.At(feet + new Vector3(x * beside, Sole, z * beside));
            for (int down = 0; down <= MostOver; down++, cell = cell.Next(BlockSide.Down)) if (!grid[cell].IsEmpty) return true;
        }
        return false;
    }

    /// <summary>Whether someone who lies there lies on top of it.</summary>
    /// <param name="give">How far (m) under the top of a block they may be.</param>
    public bool Tops(Vector3 feet, float give)
    {
        foreach (var (min, max) in Boxes)
            if (feet.X > min.X && feet.X < max.X && feet.Z > min.Z && feet.Z < max.Z && feet.Y > max.Y - give) return true;
        return false;
    }

    /// <summary>Whether a grid has what it takes to roll, walk or hover.</summary>
    public static bool Rolls(BlockGrid grid, BlockCatalog catalog, CarRulesPrototype rules)
    {
        int count = grid.BlockCount;
        if (count == 0 || count > rules.MostBlocks) return false;
        int carries = 0, legs = 0;
        foreach (var (cell, _) in Blocks(grid))
        {
            var part = PartOf(grid, catalog, cell);
            if (part is CarPart.Wheel or CarPart.SprungWheel or CarPart.Tread or CarPart.Leg or CarPart.Pad) carries++;
            if (part == CarPart.Leg) legs++;
        }
        return carries >= rules.LeastWheels || legs >= rules.LeastLegs;
    }

    public static CarLayout Of(BlockGrid grid, BlockCatalog catalog, BlockSide forward)
    {
        var blocks = Blocks(grid).ToList();
        float mass = 0f;
        Vector3 center = Vector3.Zero, min = new(float.PositiveInfinity), max = new(float.NegativeInfinity), low = min, high = max;
        int tanks = 0;
        var solid = new List<(Vector3 Min, Vector3 Max)>();
        var (wheels, engines) = (new List<(BlockCell Cell, BlockSide Facing, bool Sprung)>(), new List<BlockCell>());
        var gear = new List<(BlockCell Cell, BlockSide Facing, CarPart Part)>();
        foreach (var (cell, block) in blocks)
        {
            var kind = catalog.Find(grid.IdOf(block));
            float weighs = kind?.Mass ?? 0f;
            mass += weighs;
            center += cell.Center * weighs;
            min = Vector3.Min(min, cell.Corner);
            max = Vector3.Max(max, cell.Corner + Vector3.One);
            switch (kind?.Part)
            {
                case CarPart.Wheel or CarPart.SprungWheel: wheels.Add((cell, block.Facing, kind.Part == CarPart.SprungWheel)); continue;
                case CarPart.Tank: tanks++; break;
                case CarPart.Engine: engines.Add(cell); break;
                case CarPart.Tread or CarPart.Leg or CarPart.Pad: gear.Add((cell, block.Facing, kind.Part)); break;
            }
            var (least, most) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
            foreach (var box in catalog.ShapeAt(grid, cell).Boxes)
                if (box.Collide) (least, most) = (Vector3.Min(least, cell.Corner + box.Min), Vector3.Max(most, cell.Corner + box.Max));
            if (least.X > most.X) continue;
            solid.Add((least, most));
            (low, high) = (Vector3.Min(low, least), Vector3.Max(high, most));
        }
        if (mass <= 0f) return new CarLayout { Forward = forward };
        center /= mass;

        var inertia = new Matrix4x4 { M44 = 1f };
        foreach (var (cell, block) in blocks)
        {
            float weighs = catalog.Find(grid.IdOf(block))?.Mass ?? 0f;
            Vector3 d = cell.Center - center;
            float own = weighs / 6f;
            inertia.M11 += own + weighs * (d.Y * d.Y + d.Z * d.Z);
            inertia.M22 += own + weighs * (d.X * d.X + d.Z * d.Z);
            inertia.M33 += own + weighs * (d.X * d.X + d.Y * d.Y);
            inertia.M12 -= weighs * d.X * d.Y;
            inertia.M13 -= weighs * d.X * d.Z;
            inertia.M23 -= weighs * d.Y * d.Z;
        }
        (inertia.M21, inertia.M31, inertia.M32) = (inertia.M12, inertia.M13, inertia.M23);
        Matrix4x4.Invert(inertia, out var inverse);

        var driven = Driven(grid, catalog, engines);
        Vector3 ahead = forward.Normal();
        float front = 0f, rear = 0f;
        if (wheels.Count > 0) (front, rear) = (wheels.Max(w => Vector3.Dot(w.Cell.Center, ahead)), wheels.Min(w => Vector3.Dot(w.Cell.Center, ahead)));
        var rolling = wheels.Where(w => w.Facing.Normal().Y == 0f).Select(w => new Wheel(w.Cell, w.Cell.Center, -w.Facing.Normal(), w.Sprung, driven.Contains(w.Cell),
            Vector3.Dot(w.Cell.Center, ahead) > (front + rear) * 0.5f + 0.1f)).ToList();

        // A tread that lies on its side carries nothing.
        var runners = gear.Where(g => g.Part != CarPart.Tread || g.Facing.Normal().Y == 0f)
            .Select(g => new Runner(g.Cell, g.Part, g.Cell.Center, -g.Facing.Normal() with { Y = 0f }, driven.Contains(g.Cell))).ToList();

        // The wheels count for how wide it is, but not for how low.
        if (low.X > high.X) (low, high) = (min, max);
        foreach (var wheel in rolling)
        {
            Vector3 side = new(0.35f, 0f, 0.35f);
            low = Vector3.Min(low, (wheel.At - side) with { Y = low.Y });
            high = Vector3.Max(high, (wheel.At + side) with { Y = high.Y });
        }
        var corners = new List<Vector3>();
        var size = high - low;
        int nx = Along(size.X), ny = Along(size.Y), nz = Along(size.Z);
        for (int x = 0; x <= nx; x++)
        for (int y = 0; y <= ny; y++)
        for (int z = 0; z <= nz; z++)
            if (x == 0 || x == nx || y == 0 || y == ny || z == 0 || z == nz) corners.Add(low + size * new Vector3((float)x / nx, (float)y / ny, (float)z / nz));
        static int Along(float length) => Math.Clamp((int)MathF.Ceiling(length / Apart), 2, MostAlong);

        return new CarLayout
        {
            Mass = mass, Center = center, InverseInertia = inverse, Wheels = rolling, TankCount = tanks, Engines = engines.Count,
            DrivenWheels = rolling.Count(w => w.Driven), Gear = runners, DrivenTreads = runners.Count(r => r.Driven), Forward = forward, Min = min, Max = max,
            Corners = corners, Boxes = solid,
            CornerCells = [.. corners.Select(c => blocks.MinBy(b => Vector3.DistanceSquared(c, Vector3.Clamp(c, b.Cell.Corner, b.Cell.Corner + Vector3.One)) * 4f + Vector3.DistanceSquared(c, b.Cell.Center)).Cell)],
        };
    }

    public static bool HasWheels(BlockGrid grid, BlockCatalog catalog) => Blocks(grid).Any(b => PartOf(grid, catalog, b.Cell) is CarPart.Wheel or CarPart.SprungWheel);

    /// <summary>It has treads, legs or hover pads.</summary>
    public static bool HasGear(BlockGrid grid, BlockCatalog catalog) => Blocks(grid).Any(b => PartOf(grid, catalog, b.Cell) is CarPart.Tread or CarPart.Leg or CarPart.Pad);

    public static IEnumerable<BlockCell> Tanks(BlockGrid grid, BlockCatalog catalog) => Blocks(grid).Where(b => PartOf(grid, catalog, b.Cell) == CarPart.Tank).Select(b => b.Cell);

    public static CarPart PartOf(BlockGrid grid, BlockCatalog catalog, BlockCell cell) =>
        grid[cell] is { IsEmpty: false } block ? catalog.Find(grid.IdOf(block))?.Part ?? CarPart.None : CarPart.None;

    /// <summary>
    /// The wheels and treads that turn with an engine: axles join it where one end of them touches it, and each other where an end of the one
    /// touches the other. A wheel hangs on whatever it sits against, and so does a tread, which
    /// takes along those before and behind it.
    /// </summary>
    private static HashSet<BlockCell> Driven(BlockGrid grid, BlockCatalog catalog, List<BlockCell> engines)
    {
        var (seen, wheels, open) = (new HashSet<BlockCell>(engines), new HashSet<BlockCell>(), new Queue<BlockCell>(engines));
        while (open.TryDequeue(out var cell))
            for (int s = 0; s < BlockSides.Count; s++)
            {
                var side = (BlockSide)s;
                var next = cell.Next(side);
                bool out_ = PartOf(grid, catalog, cell) == CarPart.Engine || Along(grid[cell].Facing, side);
                switch (PartOf(grid, catalog, next))
                {
                    case CarPart.Tread when out_ && grid[next].Facing == side.Opposite() || SameTrack(cell, next, side):
                        wheels.Add(next);
                        if (seen.Add(next)) open.Enqueue(next);
                        break;
                    case CarPart.Axle when out_ || Along(grid[next].Facing, side):
                        if (seen.Add(next)) open.Enqueue(next);
                        break;
                    case CarPart.Wheel or CarPart.SprungWheel when out_ && grid[next].Facing == side.Opposite():
                        wheels.Add(next);
                        break;
                }
            }
        return wheels;

        bool SameTrack(BlockCell a, BlockCell b, BlockSide side) => PartOf(grid, catalog, a) == CarPart.Tread
            && grid[a].Facing == grid[b].Facing && side.Normal().Y == 0f && !Along(grid[a].Facing, side);
        static bool Along(BlockSide a, BlockSide b) => a == b || a == b.Opposite();
    }

    public static IEnumerable<(BlockCell Cell, Block Block)> Blocks(BlockGrid grid)
    {
        foreach (var chunk in grid.Chunks)
            for (int x = 0; x < BlockChunk.Size; x++)
            for (int y = 0; y < BlockChunk.Size; y++)
            for (int z = 0; z < BlockChunk.Size; z++)
                if (chunk[x, y, z] is { IsEmpty: false } block)
                    yield return (new BlockCell((chunk.X << BlockChunk.Bits) + x, (chunk.Y << BlockChunk.Bits) + y, (chunk.Z << BlockChunk.Bits) + z), block);
    }
}
