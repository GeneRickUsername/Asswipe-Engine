using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Asswipe.Shared.Components.Craft;

namespace Asswipe.Shared.Craft;

/// <summary>
/// Compact, deterministic serialization and preset factory for continuous <see cref="HullCage"/> and
/// <see cref="FrameGraph"/> craft assemblies. Allows both hand-authored YAML (<c>preset: ShermanWelded</c>)
/// and full Factory Floor / in-game edits (<c>data: "{...}"</c>) to round-trip cleanly through
/// <c>Assets/Crafts/*.yml</c> and <c>MapSerializer</c>.
/// </summary>
public static class CraftDesign
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        WriteIndented = false
    };

    // -------------------------------------------------------------------------
    // Preset Factories
    // -------------------------------------------------------------------------

    public static HullCage CreateHullPreset(string? preset)
    {
        string key = (preset ?? string.Empty).Trim();
        return key.ToLowerInvariant() switch
        {
            "armorplate" or "plate" => HullPresets.CreateArmorPlate(),
            "planesmooth" or "fuselagesmooth" => HullPresets.CreatePlaneFuselage(smooth: true, canopyGlass: true),
            "planehard" or "fuselagehard" => HullPresets.CreatePlaneFuselage(smooth: false, canopyGlass: true),
            "boathull" or "boat" => HullPresets.CreateBoatHull(hardChine: true),
            "shermanwelded" or "m4a3" => HullPresets.CreateShermanHull(castRounded: false),
            "shermancast" or "m4a1" => HullPresets.CreateShermanHull(castRounded: true),
            "shermanturret" or "turret" => HullPresets.CreateShermanTurret(castRounded: true),
            "shermanturretwelded" => HullPresets.CreateShermanTurret(castRounded: false),
            "stationring" or "ring" => HullPresets.CreateStationRing(),
            "shuttlehull" or "shuttle" => HullPresets.CreatePlaneFuselage(length: 9.0f, width: 3.6f, height: 2.8f, smooth: false, canopyGlass: true),
            "shiphull" or "ship" => HullPresets.CreateBoatHull(length: 24.0f, beam: 6.6f, depth: 3.4f, openDeck: false),
            "bargehull" or "barge" => HullPresets.CreateBoatHull(length: 12.0f, beam: 4.6f, depth: 1.5f, hardChine: true),
            "stationbay" or "dock" => HullPresets.CreateStationRing(majorRadius: 8.0f, corridorWidth: 3.4f, corridorHeight: 3.0f, segments: 8, smooth: false),
            _ => HullPresets.CreateArmorPlate()
        };
    }

    public static FrameGraph CreateFramePreset(string? preset)
    {
        string key = (preset ?? string.Empty).Trim();
        switch (key.ToLowerInvariant())
        {
            case "singlebeam":
            case "pole":
            case "beam":
            {
                var g = new FrameGraph();
                g.AddBeam(new Vector3(0f, 0f, -0.75f), new Vector3(0f, 0f, 0.75f), 0.045f, BeamProfile.SquareTruss, HullMaterialKind.StructuralSteel);
                return g;
            }
            case "rollcage":
                return FrameGraph.CreateChassisBox(new Vector3(-0.7f, 0f, -1.0f), new Vector3(0.7f, 1.0f, 1.0f), 0.04f, BeamProfile.RoundTube);
            case "chassisbox":
            case "chassis":
            default:
                return FrameGraph.CreateChassisBox(new Vector3(-0.95f, 0f, -1.9f), new Vector3(0.95f, 0.75f, 1.9f), 0.05f, BeamProfile.SquareTruss);
        }
    }

    // -------------------------------------------------------------------------
    // Component Hydration (Preset / Data -> Live Cage/Graph)
    // -------------------------------------------------------------------------

    public static HullCage? ResolveHull(ref HullCageComponent comp)
    {
        if (comp.Cage != null) return comp.Cage;
        if (!string.IsNullOrWhiteSpace(comp.Data))
            comp.Cage = DeserializeHull(comp.Data);
        if (comp.Cage == null && !string.IsNullOrWhiteSpace(comp.Preset))
            comp.Cage = CreateHullPreset(comp.Preset);
        return comp.Cage;
    }

    public static FrameGraph? ResolveFrame(ref FrameGraphComponent comp)
    {
        if (comp.Graph != null) return comp.Graph;
        if (!string.IsNullOrWhiteSpace(comp.Data))
            comp.Graph = DeserializeFrame(comp.Data);
        if (comp.Graph == null && !string.IsNullOrWhiteSpace(comp.Preset))
            comp.Graph = CreateFramePreset(comp.Preset);
        return comp.Graph;
    }

    /// <summary>Snapshots live <see cref="HullCage"/> geometry into <see cref="HullCageComponent.Data"/> for YAML persistence.</summary>
    public static void SyncHullData(ref HullCageComponent comp)
    {
        if (comp.Cage != null)
            comp.Data = SerializeHull(comp.Cage);
    }

    /// <summary>Snapshots live <see cref="FrameGraph"/> geometry into <see cref="FrameGraphComponent.Data"/> for YAML persistence.</summary>
    public static void SyncFrameData(ref FrameGraphComponent comp)
    {
        if (comp.Graph != null)
            comp.Data = SerializeFrame(comp.Graph);
    }

    // -------------------------------------------------------------------------
    // JSON Serialization DTOs
    // -------------------------------------------------------------------------

    private sealed class HullDto
    {
        public int Subdiv { get; set; }
        public List<float[]> V { get; set; } = new();      // [x, y, z, r, g, b, a]
        public List<float[]> E { get; set; } = new();      // [a, b, crease]
        public List<FaceDto> F { get; set; } = new();
        public List<StampDto>? St { get; set; }
    }

    private sealed class FaceDto
    {
        public int[] I { get; set; } = Array.Empty<int>();
        public float T { get; set; } = 35f;
        public int M { get; set; }
        public int Slot { get; set; }
        public int S { get; set; }
        public float D { get; set; }
    }

    /// <summary>A <see cref="HullStamp"/>: P is where it is, O which way it faces, Z its numbers in the order of <see cref="StampNumbers"/>.</summary>
    private sealed class StampDto
    {
        public int I { get; set; }
        public int On { get; set; }
        public string N { get; set; } = string.Empty;
        public float[] P { get; set; } = [];
        public float[] O { get; set; } = [];
        public bool U { get; set; }
        public bool Mi { get; set; }
        public bool NoRoof { get; set; }
        public int S { get; set; }
        public int F { get; set; }
        public int M { get; set; }
        public int Slot { get; set; }
        public float[] Z { get; set; } = [];
    }

    private static float[] StampNumbers(HullStamp s) =>
        [R(s.Width), R(s.Height), R(s.Corner), R(s.RimWidth), R(s.RimHeight), R(s.Rise), R(s.Taper), R(s.RoofPeak), R(s.ThicknessMm), R(s.Turn)];

    private static StampDto Pack(HullStamp s) => new()
    {
        I = s.Id, On = s.Parent, N = s.Name, P = [R(s.Position.X), R(s.Position.Y), R(s.Position.Z)], O = [R(s.Out.X), R(s.Out.Y), R(s.Out.Z)], U = s.Upright, Mi = s.Mirror, NoRoof = !s.Roof,
        S = (int)s.Shape, F = (int)s.Fill, M = (int)s.Material, Slot = s.Paint, Z = StampNumbers(s)
    };

    private static HullStamp? Unpack(StampDto d)
    {
        if (d.P.Length < 3 || d.O.Length < 3 || d.Z.Length < 10 || d.I <= 0) return null;
        return new HullStamp
        {
            Id = d.I, Parent = d.On, Name = d.N, Position = new(d.P[0], d.P[1], d.P[2]), Out = new(d.O[0], d.O[1], d.O[2]), Upright = d.U, Mirror = d.Mi, Roof = !d.NoRoof,
            Shape = (HullStampShape)d.S, Fill = (HullStampFill)d.F, Material = (HullMaterialKind)d.M, Paint = d.Slot,
            Width = d.Z[0], Height = d.Z[1], Corner = d.Z[2], RimWidth = d.Z[3], RimHeight = d.Z[4], Rise = d.Z[5], Taper = d.Z[6], RoofPeak = d.Z[7], ThicknessMm = d.Z[8], Turn = d.Z[9]
        };
    }

    private sealed class FrameDto
    {
        public List<float[]> N { get; set; } = new();      // [x, y, z, anchored(0|1)]
        public List<BeamDto> B { get; set; } = new();
    }

    private sealed class BeamDto
    {
        public int A { get; set; }
        public int B { get; set; }
        public int P { get; set; }
        public float R { get; set; } = 0.045f;
        public int M { get; set; }
        public int Slot { get; set; }
        public bool Cl { get; set; } = true;
    }

    public static string SerializeHull(HullCage cage)
    {
        var dto = new HullDto { Subdiv = cage.SubdivisionLevel };
        foreach (var v in cage.Vertices)
            dto.V.Add([R(v.Position.X), R(v.Position.Y), R(v.Position.Z), R(v.Color.X), R(v.Color.Y), R(v.Color.Z), R(v.Color.W)]);
        foreach (var e in cage.Edges)
            dto.E.Add([e.A, e.B, R(e.Crease)]);
        foreach (var f in cage.Faces)
        {
            dto.F.Add(new FaceDto
            {
                I = f.Vertices,
                T = R(f.ThicknessMm),
                M = (int)f.Material,
                Slot = f.MaterialSlot,
                S = (int)f.Sector,
                D = R(f.DetailTileMetres)
            });
        }
        if (cage.Stamps.Count > 0) dto.St = cage.Stamps.ConvertAll(Pack);
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    public static HullCage? DeserializeHull(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<HullDto>(json, JsonOpts);
            if (dto == null || dto.V.Count == 0) return null;
            var cage = new HullCage { SubdivisionLevel = Math.Clamp(dto.Subdiv, 0, 2) };
            foreach (var v in dto.V)
            {
                if (v.Length < 3) continue;
                var pos = new Vector3(v[0], v[1], v[2]);
                var col = v.Length >= 7 ? new Vector4(v[3], v[4], v[5], v[6]) : Vector4.One;
                cage.Vertices.Add(new HullVertex(pos, col));
            }
            foreach (var f in dto.F)
            {
                if (f.I == null || f.I.Length < 3) continue;
                int idx = cage.AddFace(f.I, f.T, (HullMaterialKind)f.M, (HullSectorKind)f.S, f.Slot);
                cage.Faces[idx].DetailTileMetres = f.D;
            }
            foreach (var e in dto.E)
            {
                if (e.Length >= 3)
                    cage.SetEdgeCrease((int)e[0], (int)e[1], e[2]);
            }
            foreach (var s in dto.St ?? [])
                if (Unpack(s) is { } stamp) cage.Stamps.Add(stamp);
            cage.MarkDirty();
            return cage;
        }
        catch
        {
            return null;
        }
    }

    public static string SerializeFrame(FrameGraph graph)
    {
        var dto = new FrameDto();
        foreach (var n in graph.Nodes)
            dto.N.Add([R(n.Position.X), R(n.Position.Y), R(n.Position.Z), n.Anchored ? 1f : 0f]);
        foreach (var b in graph.Beams)
        {
            dto.B.Add(new BeamDto
            {
                A = b.NodeA,
                B = b.NodeB,
                P = (int)b.Profile,
                R = R(b.Radius),
                M = (int)b.Material,
                Slot = b.MaterialSlot,
                Cl = b.Climbable
            });
        }
        return JsonSerializer.Serialize(dto, JsonOpts);
    }

    public static FrameGraph? DeserializeFrame(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<FrameDto>(json, JsonOpts);
            if (dto == null || dto.N.Count == 0) return null;
            var graph = new FrameGraph();
            foreach (var n in dto.N)
            {
                if (n.Length >= 3)
                    graph.Nodes.Add(new FrameNode(new Vector3(n[0], n[1], n[2]), n.Length >= 4 && n[3] > 0.5f));
            }
            foreach (var b in dto.B)
            {
                if (b.A >= 0 && b.A < graph.Nodes.Count && b.B >= 0 && b.B < graph.Nodes.Count && b.A != b.B)
                {
                    graph.Beams.Add(new FrameBeam
                    {
                        NodeA = b.A,
                        NodeB = b.B,
                        Profile = (BeamProfile)b.P,
                        Radius = b.R > 0.005f ? b.R : 0.045f,
                        Material = (HullMaterialKind)b.M,
                        MaterialSlot = b.Slot,
                        Climbable = b.Cl
                    });
                }
            }
            graph.MarkDirty();
            return graph;
        }
        catch
        {
            return null;
        }
    }

    private static float R(float v) => float.IsFinite(v) ? MathF.Round(v, 4) : 0f;
}
