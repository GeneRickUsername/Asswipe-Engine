using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What people build with wheels: what its blocks add up to, and how it drives on flat ground, with the shipped numbers.</summary>
public sealed class CarTests
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        foreach (string folder in new[] { "Blocks", "Cars" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });

    private const float Tick = 1f / 60f;
    private static readonly BlockCatalog Blocks = new(id => Loaded.Value.TryIndex<BlockPrototype>(id));
    private static CarRulesPrototype Rules => Loaded.Value.Index<CarRulesPrototype>(CarRulesPrototype.DefaultId);

    private static void Put(BlockGrid grid, string block, int x, int y, int z, BlockSide facing = BlockSide.Down) =>
        grid[new BlockCell(x, y, z)] = new Block(grid.TypeOf(block), facing);

    /// <summary>The test car of the pull request: engine behind, tank in front, a frame between them, and four wheels. It drives north (-Z).</summary>
    public static BlockGrid Buggy(string wheel = "SprungWheel")
    {
        var grid = new BlockGrid();
        Put(grid, "FuelTank", 0, 0, -1);
        Put(grid, "Axle", 0, 0, 0, BlockSide.West);
        for (int z = 1; z <= 2; z++) Put(grid, "TubeFrame", 0, 0, z);
        Put(grid, "Engine", 0, 0, 3);
        Put(grid, "TubeFrame", -1, 0, 1);
        Put(grid, "TubeFrame", 1, 0, 1);
        Put(grid, "TubeFrame", -1, 0, 2);
        Put(grid, "TubeFrame", 1, 0, 2);
        foreach (int z in new[] { 0, 3 })
        {
            Put(grid, wheel, -1, 0, z, BlockSide.East);
            Put(grid, wheel, 1, 0, z, BlockSide.West);
        }
        return grid;
    }

    /// <summary>A car on level ground at y = 0, with an optional wall in its way.</summary>
    private sealed class Drive
    {
        public readonly CarLayout Car;
        public ShipMotion Motion;
        public CarEngine Engine;
        public float? Wall;
        /// <summary>How high the ground and the water are at some z.</summary>
        public Func<double, float> Land = _ => 0f, Sea = _ => float.NegativeInfinity;
        public CarGear Gear => _body.Gear;
        public float Slides => _body.Slides;
        /// <summary>The hardest push of any step on each of its blocks (Ns).</summary>
        public readonly Dictionary<BlockCell, float> Struck = new();
        public CarFixture[] Fixtures { set => _body.Fixtures = value; }
        /// <summary>The wall is only this wide: from here to there across the way.</summary>
        public (float From, float To)? Post;
        public double Burnt;
        private readonly CarBody _body;

        public Drive(BlockGrid grid)
        {
            Car = CarLayout.Of(grid, Blocks, BlockSide.North);
            _body = new CarBody(Car, Rules);
            Motion = new ShipMotion(new(0, Car.Center.Y, 0), Quaternion<double>.Identity, default, default, default);
        }

        public float Speed => CarBody.SpeedOf(Motion, Car.Forward);
        public Vector3 Up => Vector3.Transform(Vector3.UnitY, new SpacePose(default, Motion.Rotation).TurnFloat);

        public Drive Run(float seconds, CarInput input, bool fuel = true)
        {
            for (int i = 0; i < seconds / Tick; i++)
            {
                Engine = Engine.Step(Rules, input, fuel, Speed / Rules.WheelRadius * 60f / MathF.Tau, _body.Pulling > 0, Tick, out float torque, out float burnt);
                Burnt += burnt;
                Motion = _body.Step(Motion, Car.Center, new Vector3(0, -9.81f, 0), input.Steer, torque, input.Brake, Tick, Look, input.Reverse ? -input.Gas : input.Gas, Engine.Running, Water);
                foreach (var (cell, push) in _body.Struck) Struck[cell] = MathF.Max(Struck.GetValueOrDefault(cell), push.Length());
            }
            return this;
        }

        private bool Look(Vector3 from, Vector3 way, float most, out float distance, out Vector3 normal)
        {
            (distance, normal) = (float.PositiveInfinity, Vector3.UnitY);
            float z = (float)Motion.Position.Z + from.Z, y = (float)Motion.Position.Y + from.Y - Land(z);
            if (way.Y < -1e-6f && y >= 0f) distance = y / -way.Y;
            if (Wall is { } wall && way.Z < -1e-6f && z >= wall && (z - wall) / -way.Z is var far && far < distance && (Post is not { } post || from.X >= post.From && from.X <= post.To)) (distance, normal) = (far, Vector3.UnitZ);
            return distance <= most;
        }

        private bool Water(Vector3 from, out float over, out Vector3 up)
        {
            (over, up) = ((float)Motion.Position.Y + from.Y - Sea(Motion.Position.Z + from.Z), Vector3.UnitY);
            return float.IsFinite(over);
        }
    }

    [Fact]
    public void TheEngineTurnsWhatItsAxlesReach()
    {
        var car = CarLayout.Of(Buggy(), Blocks, BlockSide.North);
        Assert.Equal((4, 2, 1, 1), (car.Wheels.Count, car.DrivenWheels, car.Engines, car.TankCount));
        Assert.All(car.Wheels, w => Assert.Equal((w.Cell.Z == 3, w.Cell.Z == 0), (w.Driven, w.Steers)));

        // An axle along the car joins the front one to the engine: all four pull.
        var grid = Buggy();
        Put(grid, "Axle", 0, 0, 1, BlockSide.South);
        Put(grid, "Axle", 0, 0, 2, BlockSide.South);
        Assert.Equal(4, CarLayout.Of(grid, Blocks, BlockSide.North).DrivenWheels);
        Assert.True(CarLayout.Rolls(grid, Blocks, Rules));
        Assert.False(CarLayout.Rolls(new BlockGrid(), Blocks, Rules));
    }

    [Theory]
    [InlineData("SprungWheel")]
    [InlineData("Wheel")]
    public void ItStandsStillOnItsWheels(string wheel)
    {
        var drive = new Drive(Buggy(wheel)).Run(4, default);
        Assert.InRange(drive.Motion.Velocity.Length, 0, 0.03);
        Assert.InRange(drive.Up.Y, 0.995f, 1f);
        // Its floor is clear of the ground.
        Assert.InRange(drive.Motion.Position.Y - drive.Car.Center.Y, wheel == "Wheel" ? 0.03 : 0.1, 0.4);
        Assert.InRange(drive.Motion.Felt.Y, 9.5f, 10.1f);
    }

    [Fact]
    public void ItGoesStopsAndReverses()
    {
        var drive = new Drive(Buggy()).Run(2, new CarInput(Start: true));
        Assert.True(drive.Engine.Running);
        Assert.InRange(drive.Engine.Revs, 700, 1000);
        Assert.InRange(MathF.Abs(drive.Speed), 0f, 0.1f);

        drive.Run(5, new CarInput(Gas: 1f, Start: true));
        float fast = drive.Speed;
        Assert.InRange(fast, 12f, 40f);
        Assert.True(drive.Motion.Position.Z < -20);
        Assert.InRange(Math.Abs(drive.Motion.Position.X), 0, 0.5);
        Assert.InRange(drive.Burnt, 0.005, 0.2);
        Assert.InRange(new Drive(Buggy()).Run(2, new CarInput(Start: true)).Run(40, new CarInput(Gas: 1f, Start: true)).Speed, 25f, 60f);

        // Letting go slows it a little, the brake a lot.
        Assert.InRange(drive.Run(1, new CarInput(Start: true)).Speed, fast * 0.5f, fast - 0.3f);
        Assert.InRange(MathF.Abs(drive.Run(5, new CarInput(Brake: 1f, Start: true)).Speed), 0f, 0.05f);
        Assert.InRange(drive.Up.Y, 0.99f, 1f);
        Assert.InRange(drive.Run(3, new CarInput(Gas: 1f, Start: true, Reverse: true)).Speed, -20f, -3f);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void ItTurnsTheWayTheWheelIsTurnedWithoutTippingOver(float steer)
    {
        var drive = new Drive(Buggy()).Run(2, new CarInput(Start: true)).Run(3, new CarInput(Gas: 1f, Start: true)).Run(2, new CarInput(Steer: steer, Gas: 0.3f, Start: true));
        // It drove towards -Z, so its right is +X.
        Assert.True(drive.Motion.Position.X * steer > 2, $"{drive.Motion.Position}");
        Assert.InRange(drive.Up.Y, 0.9f, 1f);
    }

    [Fact]
    public void AWallStopsIt()
    {
        var drive = new Drive(Buggy()) { Wall = -15f }.Run(2, new CarInput(Start: true)).Run(5, new CarInput(Gas: 1f, Start: true));
        Assert.InRange(drive.Motion.Position.Z, -15.0, -10.0);
        Assert.InRange(drive.Up.Y, 0.8f, 1f);
        Assert.InRange(drive.Motion.Velocity.Length, 0, 1.5);
    }

    [Theory]
    [InlineData(0.3f)]
    [InlineData(-0.8f)]
    public void APostStopsItToo(float x)
    {
        var drive = new Drive(Buggy()) { Wall = -15f, Post = (x - 0.26f, x + 0.26f) }.Run(2, new CarInput(Start: true)).Run(5, new CarInput(Gas: 1f, Start: true));
        Assert.True(drive.Motion.Position.Z > -15.0, $"{drive.Motion.Position}");
    }

    /// <summary>Someone standing in front is hit from the front, someone beside it isn't, and someone on top is under its feet.</summary>
    [Fact]
    public void ItKnowsWhatItHitsAndWhere()
    {
        var car = CarLayout.Of(Buggy(), Blocks, BlockSide.North);
        var strike = new CarStrike(car, Rules);
        Vector3 front = new(car.Center.X, car.Min.Y - 0.3f, car.Boxes.Min(b => b.Min.Z)), coming = Vector3.UnitZ * 10f;

        CarStrike.Contact? At(Vector3 feet, Vector3 moves) => strike.Find(feet, Vector3.UnitY, moves, Rules.PersonRadius, Rules.PersonHeight, Tick);
        var hit = At(front - Vector3.UnitZ * 0.2f, coming);
        Assert.True(hit is { } h && Vector3.Distance(h.Normal, -Vector3.UnitZ) < 0.1f && MathF.Abs(h.Closing - 10f) < 0.1f && MathF.Abs(h.Depth - 0.1f) < 0.02f, $"{hit}");
        // At speed it is well inside before anyone looks.
        hit = At(front + Vector3.UnitZ * 0.4f, coming * 5f);
        Assert.True(hit is { } deep && deep.Normal.Z < -0.9f && deep.Depth > 0.6f, $"{hit}");
        Assert.Null(At(front - Vector3.UnitZ * 0.5f, coming));
        Assert.Null(At(front + new Vector3(-4f, 0f, 2f), coming));

        var top = car.Boxes.MaxBy(b => b.Max.Y);
        hit = At(new Vector3((top.Min.X + top.Max.X) / 2f, top.Max.Y - 0.05f, (top.Min.Z + top.Max.Z) / 2f), -Vector3.UnitY);
        Assert.True(hit is { Normal.Y: > 0.9f }, $"{hit}");
    }

    /// <summary>Whoever it runs into isn't aboard, and falls onto the ground instead of through it.</summary>
    [Fact]
    public void OnlyWhoIsOverItsBlocksIsAboard()
    {
        var grid = Buggy();
        var car = CarLayout.Of(grid, Blocks, BlockSide.North);
        Vector3 on = new(0.5f, 1f, 1.5f), ground = new(0.5f, -0.3f, 1.5f), ahead = new(0.5f, -0.3f, -1.05f);
        Assert.True(CarLayout.Carries(grid, on, 0f));
        Assert.True(CarLayout.Carries(grid, on + Vector3.UnitY, 0f), "jumping");
        Assert.True(CarLayout.Carries(grid, on with { Y = 0.1f }, 0f), "in a frame");
        Assert.False(CarLayout.Carries(grid, ground, 0.3f), "under it");
        Assert.False(CarLayout.Carries(grid, ahead, 0.3f), "in front of it");
        Assert.True(car.Tops(on, 0.3f));
        Assert.False(car.Tops(ground, 0.3f));
        Assert.False(car.Tops(on with { Y = 0.1f }, 0.3f));
    }

    /// <summary>However it catches someone who lies there, they are never pushed into the ground.</summary>
    [Fact]
    public void NobodyIsShovedIntoTheGround()
    {
        Vector3 up = Vector3.UnitY, car = -Vector3.UnitZ * 12f;
        // Under the edge of its nose: out of the way and up.
        var shoved = CarStrike.Shoved(new Vector3(0f, -1f, 0f), car, Vector3.Normalize(new Vector3(0f, -0.8f, -0.6f)), up, Rules);
        Assert.True(shoved.Z < -12f && shoved.Y > 0f, $"{shoved}");
        // Right under it: it drives over them. And what is already faster is left alone.
        Assert.Equal(Vector3.Zero, CarStrike.Shoved(Vector3.Zero, car, -Vector3.UnitY, up, Rules));
        Assert.Equal(car * 2f, CarStrike.Shoved(car * 2f, car, -Vector3.UnitZ, up, Rules));
    }

    /// <summary>A slow bump bruises, a fast one breaks bones, and a very fast one tears limbs off, with the shipped human.</summary>
    [Fact]
    public void TheFasterTheWorse()
    {
        Assert.Equal(0f, CarStrike.Hurts(3f, Rules).Damage);
        LayerResult At(float speed)
        {
            var (damage, harm) = CarStrike.Hurts(speed, Rules);
            var dice = new SharedRandom(1);
            var arm = LayerTests.Protos.Index<BodyPartPrototype>("HumanUpperArm");
            return LayerModel.Blow(arm, new float[arm.Layers.Count], LayerTests.Protos.Index<DamagePrototype>(harm), damage, ref dice, LayerTests.Material);
        }
        Assert.True(At(6f) is { Broke: 0u, Severed: false, Total: > 2f }, $"{At(6f)}");
        Assert.True(At(13f) is { Broke: not 0u, Severed: false }, $"{At(13f)}");
        Assert.True(At(16f) is { Severed: false } torn && torn.Harm[0] > 3f, $"{At(16f)}");
        Assert.True(At(27f).Severed, $"{At(27f)}");
    }

    [Fact]
    public void AHitSharesTheSpeedByWeight()
    {
        var (struck, car) = CarStrike.Split(10f, 80f, 720f, 0f);
        Assert.Equal((9f, 1f), (struck, car));
        Assert.Equal((0f, 0f), CarStrike.Split(-3f, 80f, 720f, 0.2f));
    }

    /// <summary>Upside down it lies on its seat, which doesn't go into the ground, and the seat's bolts carry it.</summary>
    [Fact]
    public void ItsSeatHoldsItUpWhenItLiesOnItsBack()
    {
        var drive = new Drive(Buggy());
        float top = drive.Car.Boxes.Max(b => b.Max.Y);
        var seat = new CarFixture { Points = CarFixture.Round(drive.Car.Center with { Y = top + 0.5f }, new Vector3(0.6f, 1f, 0.6f), under: false) };
        drive.Fixtures = [seat];
        drive.Motion = drive.Motion with { Position = new(0, 2.5, 0), Rotation = Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitZ, Math.PI) };
        double Lowest() => seat.Points.Min(p => drive.Motion.Position.Y + Vector3.Transform(p - drive.Car.Center, new SpacePose(default, drive.Motion.Rotation).TurnFloat).Y);
        double low = double.PositiveInfinity;
        for (int i = 0; i < 180; i++) { drive.Run(Tick * 0.5f, default); low = Math.Min(low, Lowest()); }
        Assert.InRange(low, -0.05, 0.05);
        Assert.True(seat.Pushed.Length() > 1000f, $"{seat.Pushed}");
    }

    /// <summary>A wall harms the blocks in front and no others, and driving about harms none.</summary>
    [Fact]
    public void AWallHarmsWhatHitsIt()
    {
        var drive = new Drive(Buggy()) { Wall = -15f }.Run(2, new CarInput(Start: true)).Run(1, new CarInput(Gas: 1f, Start: true));
        Assert.Empty(drive.Struck.Where(s => s.Value > Rules.BlockHolds * Tick));
        drive.Struck.Clear();
        drive.Run(3, new CarInput(Gas: 1f, Start: true));
        var hardest = drive.Struck.MaxBy(s => s.Value);
        Assert.True(hardest.Key.Z <= 0, $"{hardest}");
        Assert.Contains(new BlockCell(0, 0, -1), drive.Struck.Keys);
    }

    /// <summary>Bolts take a pull up to a point. Past it one hit harms them once, as hard as it gets, however long a tick is.</summary>
    [Theory]
    [InlineData(1f / 30f)]
    [InlineData(1f / 144f)]
    public void BoltsAreHarmedByHowHardAHitIs(float dt)
    {
        float Hit(float impulse, float weight, float seconds = 1f)
        {
            var (strain, harm) = (new BoltStrain(), 0f);
            for (float t = 0f; t < seconds; t += dt)
            {
                strain = strain.Step((t == 0f ? impulse : 0f) + weight * dt, dt, 0.1f, 10000f, 30000f, out float more);
                harm += more;
            }
            return harm;
        }
        Assert.Equal(0f, Hit(900f, 0f));
        Assert.Equal(0f, Hit(0f, 8000f, 5f));
        Assert.Equal(0.5f, Hit(2000f, 0f), 3);
        Assert.Equal(1f, Hit(3000f, 0f), 3);
    }

    /// <summary>Someone who turns it on with an empty tank hears it try.</summary>
    [Fact]
    public void ItCranksInVainWithoutFuel()
    {
        var drive = new Drive(Buggy()).Run(1.5f, new CarInput(Start: true), fuel: false);
        Assert.False(drive.Engine.Running);
        Assert.InRange(drive.Engine.Revs, 100, 500);
        Assert.Equal(0f, drive.Run(6, new CarInput(Start: true), fuel: false).Engine.Revs);
        Assert.True(drive.Run(0.1f, new CarInput(Start: true)).Engine.Running);
    }

    [Fact]
    public void WheelsSlideWhenTheyAreAskedForTooMuch()
    {
        var drive = new Drive(Buggy()).Run(6, new CarInput(Gas: 1f, Start: true));
        Assert.Equal(0f, drive.Run(1, new CarInput(Gas: 0.3f, Start: true)).Slides);
        Assert.InRange(Most(0.5f, new CarInput(Brake: 0.15f, Start: true)), 0f, 0.15f);
        Assert.InRange(Most(0.5f, new CarInput(Brake: 1f, Start: true)), 0.2f, 1f);
        Assert.True(drive.Speed > 5f);
        Assert.InRange(Most(0.5f, new CarInput(Steer: 1f, Start: true)), 0.3f, 1f);
        Assert.Equal(0f, drive.Run(6, new CarInput(Brake: 1f, Start: true)).Slides);

        float Most(float seconds, CarInput input)
        {
            float most = 0f;
            for (float t = 0f; t < seconds; t += Tick) most = MathF.Max(most, drive.Run(Tick * 0.5f, input).Slides);
            return most;
        }
    }

    [Fact]
    public void ADryTankStopsTheEngine()
    {
        var drive = new Drive(Buggy()).Run(2, new CarInput(Start: true)).Run(0.1f, new CarInput(Gas: 1f, Start: true), fuel: false);
        Assert.False(drive.Engine.Running);
        Assert.False(drive.Run(3, new CarInput(Gas: 1f, Start: true), fuel: false).Engine.Running);
        Assert.False(new Drive(Buggy()).Run(3, new CarInput(Gas: 1f)).Engine.Running);
    }

    // ---------------------------------------------------------------- treads, legs and hover pads

    /// <summary>The buggy without its wheels, with something else at its sides.</summary>
    private static BlockGrid On(string part, params int[] rows)
    {
        var grid = Buggy();
        foreach (int z in new[] { 0, 3 })
        foreach (int x in new[] { -1, 1 })
            grid[new BlockCell(x, 0, z)] = default;
        foreach (int z in rows)
        {
            Put(grid, part, z is 1 or 2 ? -2 : -1, 0, z, BlockSide.East);
            Put(grid, part, z is 1 or 2 ? 2 : 1, 0, z, BlockSide.West);
        }
        return grid;
    }

    /// <summary>An engine that turns an axle to a row of treads at each side.</summary>
    private static BlockGrid Tracked()
    {
        var grid = On("Tread");
        for (int z = 0; z <= 3; z++)
        {
            Put(grid, "Tread", -2, 0, z, BlockSide.East);
            Put(grid, "Tread", 2, 0, z, BlockSide.West);
        }
        Put(grid, "Axle", -1, 0, 3, BlockSide.East);
        Put(grid, "Axle", 1, 0, 3, BlockSide.West);
        return grid;
    }

    private static readonly CarInput Idles = new(Start: true), Goes = new(Gas: 1f, Start: true);

    private static BlockGrid Built(string kind) => kind switch
    {
        "treads" => Tracked(),
        "two legs" => On("MechLeg", 2),
        "four legs" => On("MechLeg", 0, 3),
        _ => On("HoverPad", 0, 3),
    };

    /// <summary>How far it is turned to the right (radians).</summary>
    private static float Heading(Drive drive)
    {
        var ahead = Vector3.Transform(-Vector3.UnitZ, new SpacePose(default, drive.Motion.Rotation).TurnFloat);
        return MathF.Atan2(ahead.X, -ahead.Z);
    }

    [Fact]
    public void AnAxleTurnsAWholeTrack()
    {
        var car = CarLayout.Of(Tracked(), Blocks, BlockSide.North);
        Assert.Equal((8, 8, 0), (car.Gear.Count, car.DrivenTreads, car.DrivenWheels));
        var grid = Tracked();
        grid[new BlockCell(1, 0, 3)] = default;
        Assert.Equal(4, CarLayout.Of(grid, Blocks, BlockSide.North).DrivenTreads);
        Assert.True(CarLayout.Rolls(On("MechLeg", 2), Blocks, Rules));
        Assert.False(CarLayout.Rolls(On("HoverPad", 2), Blocks, Rules));
    }

    [Theory]
    [InlineData("treads", 0f, 0f)]
    [InlineData("two legs", 0.05f, 1.0f)]
    [InlineData("four legs", 0.05f, 1.0f)]
    [InlineData("pads", 0f, 0.9f)]
    public void TheEngineRaisesItAndLetsItDownAgain(string kind, float low, float high)
    {
        // The frame's floor is at 0 in its grid.
        var drive = new Drive(Built(kind)).Run(4, default);
        float Floor() => (float)drive.Motion.Position.Y - drive.Car.Center.Y;
        Assert.InRange(Floor(), low - 0.03f, low + 0.25f);
        Assert.InRange(drive.Motion.Velocity.Length, 0, 0.03);
        Assert.False(drive.Gear.Busy(default));

        drive.Run(6, Idles);
        Assert.InRange(Floor(), high - 0.12f, high + 0.25f);
        Assert.InRange(drive.Up.Y, 0.99f, 1f);
        Assert.InRange(drive.Motion.Velocity.Length, 0, 0.05);

        drive.Run(5, default);
        Assert.InRange(Floor(), low - 0.03f, low + 0.25f);
        Assert.InRange(drive.Up.Y, 0.99f, 1f);
    }

    [Theory]
    [InlineData("treads", 8f, 40f)]
    [InlineData("two legs", 4f, 5.5f)]
    [InlineData("four legs", 4f, 5.5f)]
    [InlineData("pads", 10f, 28f)]
    public void ItGoesAheadStopsAndGoesBack(string kind, float least, float most)
    {
        var drive = new Drive(Built(kind)).Run(5, Idles).Run(5, Goes);
        Assert.InRange(drive.Speed, least, most);
        Assert.InRange(MathF.Abs(Heading(drive)), 0f, 0.05f);
        Assert.InRange(drive.Up.Y, 0.95f, 1f);
        Assert.InRange(MathF.Abs(drive.Run(8, new CarInput(Brake: 1f, Start: true)).Speed), 0f, 0.1f);
        Assert.InRange(drive.Run(3, Goes with { Reverse = true }).Speed, -most, -2f);
    }

    /// <summary>All of them turn where they stand, to the side the steering wheel is turned to.</summary>
    [Theory]
    [InlineData("treads", 1f)]
    [InlineData("two legs", -1f)]
    [InlineData("four legs", 1f)]
    [InlineData("pads", -1f)]
    public void ItTurnsOnTheSpotAndWhileItGoes(string kind, float steer)
    {
        var drive = new Drive(Built(kind)).Run(5, Idles);
        var from = drive.Motion.Position;
        drive.Run(1.5f, Idles with { Steer = steer });
        Assert.InRange(Heading(drive) * steer, 0.8f, 2.2f);
        Assert.InRange((drive.Motion.Position - from).Length, 0, 0.6);

        drive = new Drive(Built(kind)).Run(5, Idles).Run(2, Goes).Run(1, Goes with { Steer = steer });
        Assert.InRange(Heading(drive) * steer, 0.3f, 1.5f);
        Assert.InRange(drive.Up.Y, 0.9f, 1f);
        // Without an engine nothing turns it.
        Assert.InRange(MathF.Abs(Heading(new Drive(Built(kind)).Run(3, new CarInput(Steer: steer)))), 0f, 0.02f);
    }

    /// <summary>Legs step up what stops wheels.</summary>
    [Theory]
    [InlineData("two legs")]
    [InlineData("four legs")]
    public void LegsClimbStairs(string kind)
    {
        // Each step is 0.4 m high and 1.5 m deep.
        var drive = new Drive(Built(kind)) { Land = z => 0.4f * Math.Clamp(MathF.Floor((float)(-z - 4) / 1.5f), 0f, 5f) }.Run(5, Idles).Run(6, Goes);
        Assert.True(drive.Motion.Position.Z < -14, $"{drive.Motion.Position}");
        Assert.InRange(drive.Motion.Position.Y - drive.Car.Center.Y, 2.8, 3.4);
        Assert.InRange(drive.Up.Y, 0.95f, 1f);
    }

    /// <summary>From a beach out over deep water with waves, and it stays afloat there when the engine stops.</summary>
    [Fact]
    public void PadsHoverOverWater()
    {
        var drive = new Drive(Built("pads")) { Land = z => z > -8 ? 0f : -50f, Sea = z => -0.3f + 0.2f * MathF.Sin((float)z * 0.4f) };
        drive.Run(5, Idles);
        Assert.False(drive.Gear.Floats);
        drive.Run(5, Goes);
        Assert.True(drive.Motion.Position.Z < -25, $"{drive.Motion.Position}");
        Assert.True(drive.Gear.Floats);
        Assert.InRange(drive.Motion.Position.Y - drive.Car.Center.Y, 0.2, 1.3);
        Assert.InRange(drive.Up.Y, 0.95f, 1f);

        drive.Run(12, default);
        Assert.InRange(drive.Motion.Position.Y - drive.Car.Center.Y, -1.1, -0.2);
        Assert.InRange(drive.Up.Y, 0.95f, 1f);
        // Afloat it is never at rest, so it isn't parked in the air when the water goes down.
        Assert.True(drive.Gear.Busy(default));
    }

    /// <summary>One pad doesn't lift just anything.</summary>
    [Fact]
    public void TooMuchWeightKeepsPadsDown()
    {
        var grid = On("HoverPad", 0, 3);
        for (int x = -1; x <= 1; x++)
        for (int z = 0; z < 4; z++)
        for (int y = 1; y <= 2; y++)
            Put(grid, "Structure", x, y, z);
        var drive = new Drive(grid).Run(6, Idles);
        Assert.InRange(drive.Motion.Position.Y - drive.Car.Center.Y, -0.05, 0.3);
    }

    /// <summary>The plates of a track are evenly spaced all the way round, and point out of it.</summary>
    [Theory]
    [InlineData(3.3f)]
    [InlineData(0f)]
    public void ATrackIsClosed(float straight)
    {
        var loop = new TrackLoop(straight, 0.35f);
        for (int i = 0; i < 200; i++)
        {
            Vector2 at = loop.At(loop.Length * i / 200, out var away), next = loop.At(loop.Length * (i + 1) / 200, out _);
            Assert.InRange(Vector2.Distance(at, next), loop.Length / 200 * 0.98f, loop.Length / 200 * 1.001f);
            Assert.Equal(1f, away.Length(), 4);
            // Ahead along the top.
            if (at.Y > 0.349f && next.Y > 0.349f) Assert.True(next.X > at.X);
            Assert.InRange(MathF.Abs(at.Y), 0f, 0.3501f);
        }
    }

    /// <summary>The knee bends forward, and both bones keep their length wherever the foot is in reach.</summary>
    [Theory]
    [InlineData(-0.25f, 0f)]
    [InlineData(-1.2f, 0.6f)]
    [InlineData(-1.2f, -0.6f)]
    public void ALegBendsToItsFoot(float down, float ahead)
    {
        var way = -Vector3.UnitZ;
        var ankle = way * ahead + new Vector3(0.25f, down, 0f);
        var (knee, reached) = LegStep.Bend(Rules, Vector3.Zero, ankle, way);
        Assert.InRange(Vector3.Distance(reached, ankle), 0f, 0.02f);
        Assert.Equal(Rules.Thigh, knee.Length(), 2);
        Assert.Equal(Rules.Shin, Vector3.Distance(knee, reached), 2);
        Assert.True(Vector3.Dot(knee - ankle * 0.5f, way) > 0.1f, $"{knee}");
    }

    /// <summary>Walking at any speed the two feet take turns, and neither is ever out of a leg's reach.</summary>
    [Theory]
    [InlineData(1f)]
    [InlineData(5f)]
    [InlineData(-3f)]
    public void FeetTakeTurns(float speed)
    {
        // Where each foot is from where it stands best, along the way it walks.
        var (foot, left, done, steps) = (new float[2], new float[2], new[] { 1f, 1f }, new int[2]);
        for (int tick = 0; tick < 600; tick++)
        for (int i = 0; i < 2; i++)
        {
            foot[i] -= speed * Tick;
            left[i] -= speed * Tick;
            var (off, moves) = (new Vector3(0, 0, foot[i]), new Vector3(0, 0, speed));
            if (done[i] >= 1f && (LegStep.Due(Rules, off, moves) && done[1 - i] >= 1f || LegStep.Overdue(Rules, off))) { (done[i], left[i]) = (0f, foot[i]); steps[i]++; }
            if (done[i] < 1f)
            {
                done[i] = MathF.Min(1f, done[i] + Tick / Rules.StepTime);
                foot[i] = float.Lerp(left[i], (moves * ((1f - done[i]) * Rules.StepTime) + LegStep.Lead(Rules, moves)).Z, done[i]);
            }
            Assert.InRange(MathF.Abs(foot[i]), 0f, 1.3f);
        }
        Assert.InRange(steps[0], 5, 40);
        Assert.InRange(Math.Abs(steps[0] - steps[1]), 0, 1);
    }
}
