using System.Numerics;
using System.Reflection;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Cars;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What is asked for of the wheels, brakes and springs of a car that drives on flat ground, without a sound device.</summary>
[Collection("Game")]
public sealed class CarWheelSoundTests
{
    private const float Tick = 1f / 60f;

    private sealed class Flat : IWorldQuery
    {
        public bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit)
        {
            hit = new WorldHit { Distance = direction.Y < -1e-5f && origin.Y >= 0.0 ? (float)(origin.Y / -direction.Y) : float.PositiveInfinity, Normal = Vector3.UnitY };
            return hit.Distance <= maxDistance;
        }
    }

    private readonly Core _core = new();
    private readonly SpaceSystem _spaces;
    private readonly ShipSystem _ships;
    private readonly CarWheelViewSystem _wheels;
    private readonly CarWheelSoundSystem _sounds;
    private readonly Entity _car;

    public CarWheelSoundTests()
    {
        foreach (string folder in new[] { "Blocks", "Cars", "Entities", "Space", "Audio" })
            _core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        _spaces = Make<SpaceSystem>();
        _ships = Make<ShipSystem>(_spaces);
        var tanks = Make<CarTankSystem>();
        _wheels = Make<CarWheelViewSystem>(_spaces, tanks);
        _sounds = Make<CarWheelSoundSystem>(Make<SoundSystem>(), _spaces, _ships, tanks, _wheels, Make<AcousticSurfaceSystem>(Make<GroundSystem>(_spaces)));
        _core.WorldQuery = new ShipWorldQuery(new Flat(), _ships);
        _spaces.Map.Add(1);
        var grid = _core.World.Create(new BlockGridComponent(), new TransformComponent { Position = _spaces.Map.Middle(1), Rotation = Quaternion.Identity, Scale = Vector3.One });
        var blocks = grid.Get<BlockGridComponent>().Grid;
        foreach (int z in new[] { 0, 3 })
        {
            blocks[new BlockCell(-1, 0, z)] = new Block(blocks.TypeOf("SprungWheel"), BlockSide.East);
            blocks[new BlockCell(1, 0, z)] = new Block(blocks.TypeOf("SprungWheel"), BlockSide.West);
        }
        _car = _core.World.Create(new CarComponent { Grid = grid, Forward = BlockSide.North, Revs = 900f }, new ShipComponent(), new SpaceComponent { Slot = 1 });
    }

    private T Make<T>(params EntitySystem[] uses) where T : EntitySystem
    {
        InjectionContext.SuppressAutoInject = true;
        T made;
        try { made = Activator.CreateInstance<T>(); }
        finally { InjectionContext.SuppressAutoInject = false; }
        (made.Core, made.Proto) = (_core, _core.PrototypeManager);
        foreach (var field in typeof(T).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            if (uses.FirstOrDefault(u => u.GetType() == field.FieldType) is { } used) field.SetValue(made, used);
        return made;
    }

    /// <summary>Lets it go on for a while.</summary>
    /// <param name="height">Of the bottom of its blocks over the ground (m), after some seconds.</param>
    private void Go(float seconds, Func<float, double> height, float speed, float brake = 0f, float slip = 0f)
    {
        for (float t = 0f; t < seconds; t += Tick)
        {
            _car.Get<ShipComponent>().Motion = new ShipMotion(new(0, height(t), 0), Quaternion<double>.Identity, new(0, 0, -speed), default, default);
            (_car.Get<CarComponent>().Speed, _car.Get<CarComponent>().Brake, _car.Get<CarComponent>().Slip) = (speed, brake, slip);
            _ships.Look();
            _wheels.Update(Tick);
            _sounds.Update(Tick);
        }
    }

    private CarWheelSoundSystem.Noise Heard => _sounds.Noises[_car];

    [Fact]
    public void WheelsRollBrakeAndSlide()
    {
        Go(1f, _ => 0.2, 0f);
        Assert.Equal(0f, Heard.Roll.Level);
        Go(1f, _ => 0.2, 10f);
        Assert.Equal("RollSoil", Heard.Roll.Sound.Id);
        Assert.InRange(Heard.Roll.Level, 0.3f, 0.9f);
        Assert.Equal((0f, 0f), (Heard.Skid.Level, Heard.Brake.Level));
        Go(1f, _ => 0.2, 10f, brake: 1f, slip: 0.35f);
        Assert.Equal("SkidSoil", Heard.Skid.Sound.Id);
        Assert.True(Heard.Skid.Level > 0.3f && Heard.Brake.Level > 0.3f && Heard.Squeal.Level < 0.01f);
        Go(0.5f, _ => 0.2, 2f, brake: 1f);
        Assert.True(Heard.Squeal.Level > 0.3f);
        Assert.Equal((0, 0), (Heard.Thuds, Heard.Stops));
        // In the air there is nothing to roll on.
        Go(1f, _ => 5, 10f);
        Assert.True(Heard.Roll.Level < 0.01f);
    }

    [Fact]
    public void ItsSpringsAreHeardWhenItLands()
    {
        Go(0.5f, _ => 2, 5f);
        Go(1.5f, t => Math.Max(0.15, 2 - t * 3), 5f);
        Assert.Equal(4, Heard.Thuds + Heard.Stops);
        _car.Get<CarComponent>().Grid = Entity.Null;
        _sounds.Update(Tick);
        Assert.Empty(_sounds.Noises);
    }
}
