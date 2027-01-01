using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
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
}
