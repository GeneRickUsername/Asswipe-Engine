using System.Numerics;
using System.Reflection;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Cars;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The legs, tracks and pads that are drawn on a car, on flat ground and without a graphics card.</summary>
[Collection("Game")]
public sealed class CarGearViewTests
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
    private readonly CarGearViewSystem _view;
    private readonly SpaceSystem _spaces;
    private readonly Entity _grid, _car;

    public CarGearViewTests()
    {
        foreach (string folder in new[] { "Blocks", "Cars", "Entities", "Space" })
            _core.Initialize(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        // Only what drawing needs of the game, none of which looks for the rest of it.
        _spaces = Make<SpaceSystem>();
        var ships = Make<ShipSystem>(_spaces);
        _view = Make<CarGearViewSystem>(_spaces, Make<CarTankSystem>());
        _core.WorldQuery = new ShipWorldQuery(new Flat(), ships);
        _spaces.Map.Add(1);
        _grid = _core.World.Create(new BlockGridComponent(), new TransformComponent { Position = _spaces.Map.Middle(1), Rotation = Quaternion.Identity, Scale = Vector3.One });
        _car = _core.World.Create(new CarComponent { Grid = _grid, Forward = BlockSide.North, Revs = 900f }, new ShipComponent(), new SpaceComponent { Slot = 1 });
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

    private void Put(string block, int x, int z, BlockSide facing)
    {
        var grid = _grid.Get<BlockGridComponent>().Grid;
        grid[new BlockCell(x, 0, z)] = new Block(grid.TypeOf(block), facing);
    }

    /// <summary>Where the car is, with the bottom of its blocks at some height, and how it goes.</summary>
    private void Go(double height, double z, float speed)
    {
        _car.Get<ShipComponent>().Motion = new ShipMotion(new(0, height, z), Quaternion<double>.Identity, new(0, 0, -speed), default, default);
        _car.Get<CarComponent>().Speed = speed;
        _view.Update(Tick);
    }

    /// <summary>Where all drawn things with one model are, from the middle of the car's blocks.</summary>
    private List<(Vector3 At, Quaternion Turn)> Drawn(string model)
    {
        var found = new List<(Vector3, Quaternion)>();
        _core.World.Query(new QueryDescription().WithAll<LoadMeshComponent, TransformComponent>(), (ref LoadMeshComponent mesh, ref TransformComponent t) =>
        {
            if (mesh.MeshPath.EndsWith($"/{model}.glb", StringComparison.Ordinal)) found.Add(((t.Position - _spaces.Map.Middle(1)).ToFloat(), t.Rotation));
        });
        return found;
    }

    [Fact]
    public void FeetStandStillWhileTheCarWalksOverThem()
    {
        Put("MechLeg", -1, 0, BlockSide.East);
        Put("MechLeg", 1, 0, BlockSide.West);
        // The middle of the blocks is 1.5 m up.
        for (int i = 0; i < 30; i++) Go(1.0, 0, 0f);
        Assert.Equal((2, 2, 2), (Drawn("leg_thigh").Count, Drawn("leg_shin").Count, Drawn("leg_foot").Count));
        Assert.All(Drawn("leg_foot"), f => Assert.InRange(f.At.Y + 1.0f, 0f, 0.12f));

        var before = Drawn("leg_foot");
        double z = 0;
        var (stood, lifted) = (0, 0);
        for (int i = 0; i < 180; i++)
        {
            z -= 4.0 * Tick;
            Go(1.0, z, 4f);
            var feet = Drawn("leg_foot");
            int up = 0;
            for (int f = 0; f < 2; f++)
            {
                float height = feet[f].At.Y + 1f, slid = feet[f].At.Z - before[f].At.Z - 4f * Tick;
                Assert.InRange(height, 0f, 0.5f);
                Assert.InRange(MathF.Abs(feet[f].At.Z - 0.5f), 0f, 1.4f);
                if (height > 0.07f) up++;
                else if (MathF.Abs(slid) < 0.002f) stood++;
            }
            // It is at full speed at once, which takes a first hurried step. From then on one foot is always down.
            if (i > 40) Assert.InRange(up, 0, 1);
            lifted += up;
            before = feet;
        }
        Assert.InRange(stood, 60, 300);
        Assert.InRange(lifted, 60, 300);
    }

    [Fact]
    public void ATrackRunsRoundItsTreads()
    {
        for (int z = 0; z < 4; z++)
        {
            Put("Tread", -1, z, BlockSide.East);
            Put("Tread", 1, z, BlockSide.West);
        }
        for (int i = 0; i < 60; i++) Go(0.2, 0, 0f);
        Assert.Equal(8, Drawn("car_tread").Count);
        var plates = Drawn("track_plate");
        Assert.InRange(plates.Count, 50, 90);
        // The lowest lie on the ground, and all of them point out of the loop.
        Assert.InRange(plates.Min(p => p.At.Y) + 0.2f, -0.02f, 0.05f);
        Assert.All(plates.Where(p => p.At.Y + 0.2f < 0.01f), p => Assert.True(Vector3.Transform(Vector3.UnitY, p.Turn).Y < -0.9f));

        // Ahead is -Z. Those on the ground stay where they are on it, so they go back along the car.
        Go(0.2, -3.0 * Tick, 3f);
        var after = Drawn("track_plate");
        for (int i = 0; i < plates.Count; i++)
            if (plates[i].At.Y + 0.2f < 0.01f && after[i].At.Y + 0.2f < 0.01f) Assert.Equal(3f * Tick, after[i].At.Z - plates[i].At.Z, 3);
    }

    [Fact]
    public void WhatIsTakenOffIsNotDrawnAnyMore()
    {
        Put("HoverPad", -1, 0, BlockSide.East);
        Put("MechLeg", 1, 0, BlockSide.West);
        Go(1.0, 0, 0f);
        Assert.Single(Drawn("hover_pad"));
        _grid.Get<BlockGridComponent>().Grid[new BlockCell(-1, 0, 0)] = default;
        Go(1.0, 0, 0f);
        Assert.Empty(Drawn("hover_pad"));
        Assert.Single(Drawn("leg_foot"));
        _core.World.Destroy(_grid);
        _view.Update(Tick);
        Assert.Empty(Drawn("leg_foot"));
    }
}
