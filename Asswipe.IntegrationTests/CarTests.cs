using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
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
                Motion = _body.Step(Motion, Car.Center, new Vector3(0, -9.81f, 0), input.Steer, torque, input.Brake, Tick, Look);
            }
            return this;
        }

        private bool Look(Vector3 from, Vector3 way, float most, out float distance, out Vector3 normal)
        {
            (distance, normal) = (float.PositiveInfinity, Vector3.UnitY);
            float y = (float)Motion.Position.Y + from.Y, z = (float)Motion.Position.Z + from.Z;
            if (way.Y < -1e-6f && y >= 0f) distance = y / -way.Y;
            if (Wall is { } wall && way.Z < -1e-6f && z >= wall && (z - wall) / -way.Z is var far && far < distance) (distance, normal) = (far, Vector3.UnitZ);
            return distance <= most;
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

    [Fact]
    public void ADryTankStopsTheEngine()
    {
        var drive = new Drive(Buggy()).Run(2, new CarInput(Start: true)).Run(0.1f, new CarInput(Gas: 1f, Start: true), fuel: false);
        Assert.False(drive.Engine.Running);
        Assert.False(drive.Run(3, new CarInput(Gas: 1f, Start: true), fuel: false).Engine.Running);
        Assert.False(new Drive(Buggy()).Run(3, new CarInput(Gas: 1f)).Engine.Running);
    }
}
