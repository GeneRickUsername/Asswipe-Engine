using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>
/// Regression tests for the semi-procedural settlement pipeline: BuildingKit prototypes, MapDocument/MapSerializer
/// YAML round-tripping of road graphs and anchored overrides, deterministic SettlementPlanner lot placement,
/// road/hub clearance, and Lipp et al. (2011) anchored overrides surviving re-seeding.
/// </summary>
public sealed class SettlementTests
{
    private static string PrototypesPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "Assets", "Prototypes");
            if (Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes");
    }

    private static SettlementComponent MakeCrossroads(SettlementStyle style = SettlementStyle.Town, int seed = 4242) => new()
    {
        On = string.Empty,
        Style = style,
        RoadClass = style == SettlementStyle.Village ? SettlementRoadClass.Dirt : SettlementRoadClass.Cobble,
        RoadWidth = 6.5f,
        Density = 0.85f,
        Seed = seed,
        AutoRoute = false,
        Nodes = new List<SettlementNode>
        {
            new() { Id = 1, X = 0, Z = 0 },
            new() { Id = 2, X = 52, Z = 0 },
            new() { Id = 3, X = -48, Z = 0 },
            new() { Id = 4, X = 0, Z = 44 },
            new() { Id = 5, X = 0, Z = -40 },
            new() { Id = 6, X = 50, Z = 44 }
        },
        Edges = new List<SettlementEdge>
        {
            new() { A = 1, B = 2 },
            new() { A = 1, B = 3 },
            new() { A = 1, B = 4 },
            new() { A = 1, B = 5 },
            new() { A = 2, B = 6 },
            new() { A = 4, B = 6 }
        },
        Overrides = new List<SettlementLotOverride>()
    };

    [Fact]
    public void SettlementPrototypes_LoadAndMapSettlementSpawnsCleanly()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());

        var kit = core.PrototypeManager.EnumeratePrototypes<SettlementBuildingPrototype>().ToDictionary(b => b.ID);
        Assert.Contains("VillageCottage", kit.Keys);
        Assert.Contains("VillageLonghouse", kit.Keys);
        Assert.Contains("VillageTavern", kit.Keys);
        Assert.Contains("TownhouseBrick", kit.Keys);
        Assert.Contains("TownShopCorner", kit.Keys);
        Assert.Contains("TownWarehouse", kit.Keys);
        Assert.Contains("CityMidriseBlock", kit.Keys);

        Assert.True(core.PrototypeManager.HasEntityPrototype("MapSettlement"));
        var ent = core.PrototypeManager.SpawnFromPrototype("MapSettlement");
        Assert.True(core.World.Has<SettlementComponent>(ent));
    }

    [Fact]
    public void SettlementComponent_MapDocumentYamlRoundTripPreservesGraphAndOverrides()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());

        var doc = new MapDocument();
        var entry = doc.Add("MapSettlement");
        core.PrototypeManager.Edit(entry, (ref SettlementComponent s) =>
        {
            s.On = "Home";
            s.Style = SettlementStyle.Village;
            s.RoadClass = SettlementRoadClass.Dirt;
            s.RoadWidth = 5.5f;
            s.Density = 0.72f;
            s.Seed = 9991;
            s.Nodes = new List<SettlementNode>
            {
                new() { Id = 1, Latitude = -30.125, Longitude = -89.875, X = 10f, Z = 20f },
                new() { Id = 2, Latitude = -30.025, Longitude = -89.775, X = 50f, Z = 20f }
            };
            s.Edges = new List<SettlementEdge>
            {
                new() { A = 1, B = 2, Width = 6.2f }
            };
            s.Overrides = new List<SettlementLotOverride>
            {
                new() { LotKey = "e0_R0", Action = SettlementLotAction.Swap, BuildingId = "VillageTavern", YawOffset = 15f },
                new() { LotKey = "e0_L0", Action = SettlementLotAction.Clear }
            };
        });

        string yaml = MapSerializer.Write(doc);
        var reparsed = MapSerializer.Parse(yaml);
        var reparsedEntry = Assert.Single(reparsed.Entities);

        var spawned = core.PrototypeManager.SpawnMapEntity(reparsedEntry);
        Assert.True(spawned.Has<SettlementComponent>());
        var comp = spawned.Get<SettlementComponent>();

        Assert.Equal("Home", comp.On);
        Assert.Equal(SettlementStyle.Village, comp.Style);
        Assert.Equal(SettlementRoadClass.Dirt, comp.RoadClass);
        Assert.Equal(9991, comp.Seed);
        Assert.Equal(2, comp.Nodes.Count);
        Assert.Equal(-30.125, comp.Nodes[0].Latitude, 3);
        Assert.Single(comp.Edges);
        Assert.Equal(6.2f, comp.Edges[0].Width, 2);
        Assert.Equal(2, comp.Overrides.Count);
        Assert.Equal(SettlementLotAction.Swap, comp.Overrides[0].Action);
        Assert.Equal("VillageTavern", comp.Overrides[0].BuildingId);
        Assert.Equal(SettlementLotAction.Clear, comp.Overrides[1].Action);
    }

    [Fact]
    public void SettlementPlanner_IsDeterministicAndClearsRoadsAndHubs()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var kit = core.PrototypeManager.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();

        var comp = MakeCrossroads(SettlementStyle.Town, seed: 7777);
        var flat = new SettlementPlanner.SurfaceContext(null, default, -1000.0, IsPlanet: false);

        var planA = SettlementPlanner.Build(comp, flat, kit);
        var planB = SettlementPlanner.Build(comp, flat, kit);

        Assert.Equal(6, planA.Roads.Count);
        Assert.Equal(6, planA.Hubs.Count);
        Assert.True(planA.Squares.Count >= 1, $"Expected closed road loop [1-2-6-4-1] to form a Town Square, got {planA.Squares.Count}");
        Assert.True(planA.Buildings.Count >= 10, $"Expected at least 10 buildings around crossroads + square, got {planA.Buildings.Count}");
        Assert.NotEmpty(planA.Props);
        Assert.NotEmpty(planA.Clearings);

        // Determinism check
        Assert.Equal(planA.Buildings.Count, planB.Buildings.Count);
        for (int i = 0; i < planA.Buildings.Count; i++)
        {
            Assert.Equal(planA.Buildings[i].LotKey, planB.Buildings[i].LotKey);
            Assert.Equal(planA.Buildings[i].BuildingId, planB.Buildings[i].BuildingId);
        }

        // Hub clearance check: no building center inside any intersection hub + half building footprint
        foreach (var b in planA.Buildings)
        {
            float halfMin = MathF.Min(b.Footprint.X, b.Footprint.Y) * 0.5f;
            foreach (var h in planA.Hubs)
            {
                double dist = (b.Position - h.Position).Length;
                Assert.True(dist >= h.Radius + halfMin, $"Building {b.LotKey} ({b.BuildingId}) encroached on hub {h.NodeId} (dist={dist:F2}m < {h.Radius + halfMin:F2}m)");
            }
        }
    }

    [Fact]
    public void SettlementPlanner_AnchoredOverridesSurviveReseed()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var kit = core.PrototypeManager.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();
        var flat = new SettlementPlanner.SurfaceContext(null, default, -1000.0, IsPlanet: false);

        var baseComp = MakeCrossroads(SettlementStyle.Town, seed: 1001);
        var basePlan = SettlementPlanner.Build(baseComp, flat, kit);
        Assert.True(basePlan.Buildings.Count >= 4);

        string swapKey = basePlan.Buildings[0].LotKey;
        string clearKey = basePlan.Buildings[1].LotKey;

        // Re-seed with a brand-new seed while keeping Swap & Clear overrides anchored
        var editedComp = MakeCrossroads(SettlementStyle.Town, seed: 99999);
        editedComp.Overrides = new List<SettlementLotOverride>
        {
            new() { LotKey = swapKey, Action = SettlementLotAction.Swap, BuildingId = "VillageTavern" },
            new() { LotKey = clearKey, Action = SettlementLotAction.Clear }
        };

        var editedPlan = SettlementPlanner.Build(editedComp, flat, kit);
        var swapped = editedPlan.Buildings.FirstOrDefault(b => b.LotKey == swapKey);
        Assert.Equal("VillageTavern", swapped.BuildingId);
        Assert.True(swapped.Anchored);
        Assert.DoesNotContain(editedPlan.Buildings, b => b.LotKey == clearKey);
    }

    [Fact]
    public void SettlementPlanner_SplitsCrossingRoadsIntoXIntersection()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var kit = core.PrototypeManager.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();
        var flat = new SettlementPlanner.SurfaceContext(null, default, -1000.0, IsPlanet: false);

        // Two crossing roads with NO shared center node: (-40,0)-(40,0) and (0,-40)-(0,40)
        var crossing = new SettlementComponent
        {
            On = string.Empty,
            Style = SettlementStyle.Town,
            RoadClass = SettlementRoadClass.Cobble,
            RoadWidth = 6.5f,
            Density = 0.85f,
            Seed = 5151,
            AutoRoute = false,
            Nodes = new List<SettlementNode>
            {
                new() { Id = 1, X = -40, Z = 0 },
                new() { Id = 2, X =  40, Z = 0 },
                new() { Id = 3, X =   0, Z = -40 },
                new() { Id = 4, X =   0, Z =  40 }
            },
            Edges = new List<SettlementEdge>
            {
                new() { A = 1, B = 2 },
                new() { A = 3, B = 4 }
            }
        };

        var plan = SettlementPlanner.Build(crossing, flat, kit);
        // Should automatically split into 4 spoke roads + 5 hubs (4 ends + 1 central '+' junction near origin)!
        Assert.Equal(4, plan.Roads.Count);
        Assert.Equal(5, plan.Hubs.Count);
        Assert.Contains(plan.Hubs, h => h.Position.Length < 1.0 && h.Radius >= 5.5f);
        // All 4 spokes should record the central hub's radius for clean sidewalk trimming
        Assert.All(plan.Roads, r => Assert.True(r.StartHubRadius > 0f && r.EndHubRadius > 0f));
    }

    [Fact]
    public void PlanetGround_TerrainGradePads_CutFlatPadAndBumpVersion()
    {
        var rules = new GroundRulesPrototype();
        var ground = new PlanetGround(radius: 10000.0, relief: 400f, seaLevel: 0.25f, plates: 8, cells: 32, seed: 4242, rules: rules);

        var dir = Vector3D.Normalize(new Vector3D<double>(0.42, 0.71, -0.56));
        var axisX = Vector3D.Normalize(Vector3D.Cross(Vector3D<double>.UnitY, dir));
        var axisZ = Vector3D.Cross(dir, axisX);

        float rawCenter = ground.RawHeightOf(dir);
        float targetHeight = rawCenter - 4.5f; // carve a 4.5 m flat terrace into the hillside
        var center = dir * (ground.Radius + targetHeight);
        var pad = TerrainGradePad.CreateLevel(center, axisX, axisZ, halfX: 10.0, halfZ: 8.0, blendMeters: 5.0, planetRadius: ground.Radius, priority: TerrainGradePad.PriorityBuilding);

        int v0 = ground.GradeVersion;
        ground.SetGradePads(ownerId: 12345, new[] { pad });
        Assert.Equal(v0 + 1, ground.GradeVersion);

        // RawHeightOf stays completely unaffected (prevents circular drift on re-seed/edit)
        Assert.Equal(rawCenter, ground.RawHeightOf(dir), precision: 4);

        // Inside the flat pad, radial height matches the exact 3D tangent plane within 1 mm
        Assert.Equal(targetHeight, ground.HeightOf(dir), precision: 3);
        var cornerDir = Vector3D.Normalize(center + axisX * 7.0 + axisZ * 5.0);
        double expectedCornerH = (Vector3D.Dot(center, dir) / Vector3D.Dot(cornerDir, dir)) - ground.Radius;
        Assert.Equal((float)expectedCornerH, ground.HeightOf(cornerDir), precision: 3);

        // Far outside the blend skirt (25 m away), terrain equals natural RawHeightOf
        var farDir = Vector3D.Normalize(center + axisX * 25.0);
        Assert.Equal(ground.RawHeightOf(farDir), ground.HeightOf(farDir), precision: 4);

        // Clearing pads restores exact original terrain and bumps GradeVersion again
        ground.ClearGradePads(ownerId: 12345);
        Assert.Equal(v0 + 2, ground.GradeVersion);
        Assert.Equal(rawCenter, ground.HeightOf(dir), precision: 4);
    }

    [Theory]
    [InlineData(0.20, 9.0)]
    [InlineData(0.34, 3.5)]
    public void StreetProfile_RoughLandGivesWalkableStreetBetweenLevelCrossroads(double grade, double smooth)
    {
        var at = Enumerable.Range(0, 51).Select(i => i * 1.0).ToArray();
        // A pit 8 m deep and a wall 6 m high.
        var land = at.Select(d => d is > 15 and < 20 ? -8.0 : d > 32 ? 6.0 : 0.0).ToArray();
        var made = StreetProfile.Walkable(at, land, start: 0.0, end: 4.0, startFlat: 5.0, endFlat: 5.0, smooth, grade);

        for (int i = 1; i < made.Length; i++)
            Assert.True(Math.Abs(made[i] - made[i - 1]) <= grade + 1e-6, $"{made[i] - made[i - 1]:0.00} m up in one at {i}");
        Assert.All(made[..6], h => Assert.Equal(0.0, h, precision: 6));
        Assert.All(made[^6..], h => Assert.Equal(4.0, h, precision: 6));
    }

    [Fact]
    public void SettlementGrading_DoorsAreLevelWithTheirStreet()
    {
        using var core = new Core(server: true);
        core.Initialize(PrototypesPath());
        var kit = core.PrototypeManager.EnumeratePrototypes<SettlementBuildingPrototype>().ToList();
        var ground = new PlanetGround(radius: 10000.0, relief: 400f, seaLevel: 0f, plates: 8, cells: 32, seed: 4242, rules: new GroundRulesPrototype());
        var frame = new PlanetFrame(default, Quaternion.Identity);
        var found = false;
        for (int latitude = -60; latitude <= 60; latitude += 20)
        {
            double Degrees(double meters) => meters / ground.Radius * 180.0 / Math.PI;
            SettlementNode Node(int id, double x, double z) => new() { Id = id, Latitude = latitude + Degrees(z), Longitude = 30 + Degrees(x) / Math.Cos(latitude * Math.PI / 180.0) };
            var comp = new SettlementComponent
            {
                On = "Home", Style = SettlementStyle.Town, RoadClass = SettlementRoadClass.Cobble, RoadWidth = 6.8f, Density = 0.82f, Seed = 4076, AutoRoute = true,
                Nodes = [Node(1, 0, 0), Node(2, 48, 0), Node(3, 48, 40), Node(4, 0, 40), Node(5, -45, 0)],
                Edges = [new() { A = 1, B = 2 }, new() { A = 2, B = 3 }, new() { A = 3, B = 4 }, new() { A = 4, B = 1 }, new() { A = 1, B = 5 }]
            };
            var plan = SettlementPlanner.Build(comp, new SettlementPlanner.SurfaceContext(ground, frame, -1000.0, IsPlanet: true), kit);
            SettlementGrading.Grade(plan, pavedRoad: true, ground, frame, ownerId: 7);

            double Over(Vector3D<double> world)
            {
                var p = frame.In(world);
                return p.Length - ground.Radius - ground.HeightOf(Vector3D.Normalize(p));
            }
            foreach (var lot in plan.Buildings)
            {
                found = true;
                var front = Vector3.Transform(Vector3.UnitZ, lot.Rotation).ToDouble();
                for (double ahead = 0.5; ahead <= 3.0; ahead += 0.5)
                    Assert.InRange(Over(lot.Position + front * (lot.Footprint.Y * 0.5 + ahead)), -1.0, 1.0);
            }
            foreach (var prop in plan.Props) Assert.InRange(Over(prop.Position), -0.3, 0.3);
            foreach (var hub in plan.Hubs) Assert.InRange(Over(hub.Position), -0.4, 0.4);
            ground.ClearGradePads(7);
        }
        Assert.True(found);
    }
}
