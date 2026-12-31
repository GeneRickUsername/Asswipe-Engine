using System.Numerics;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Craft;

public sealed class ContinuousPipeNode
{
    public Vector3 Position;
    public float VolumeLiters = 12f;
    public float PressureKpa = 101.3f;
    public float TemperatureK = 293.15f;
    public float SubstanceMoles = 0.5f;
    public bool ValveOpen = true;
    public float PumpBoostKpa = 0f;
    public bool IsVent = false;
}

public struct ContinuousPipeSegment
{
    public int NodeA;
    public int NodeB;
    public float Radius;
    public SubstanceState Carries;
    public float MaxPressureKpa;
    public bool Ruptured;
}

/// <summary>
/// Continuous 3D point-to-point fluid/gas/powder pipe graph replacing voxel <c>PipeGrid</c> cell maps.
/// Supports pressure equalization, directional pumps, shutoff valves, overpressure rupture, and metric-UV2
/// cylindrical pipe meshing inside any curved hull or station ring.
/// </summary>
public sealed class ContinuousPipeGraph
{
    public List<ContinuousPipeNode> Nodes { get; set; } = new();
    public List<ContinuousPipeSegment> Segments { get; set; } = new();
    public int Revision { get; set; } = 1;

    public int AddOrFindNode(Vector3 pos, float weldRadius = 0.04f, float volumeLiters = 12f)
    {
        float r2 = weldRadius * weldRadius;
        for (int i = 0; i < Nodes.Count; i++)
            if (Vector3.DistanceSquared(Nodes[i].Position, pos) <= r2) return i;
        int idx = Nodes.Count;
        Nodes.Add(new ContinuousPipeNode { Position = pos, VolumeLiters = MathF.Max(1f, volumeLiters) });
        Revision++;
        return idx;
    }

    public int AddPipe(Vector3 from, Vector3 to, float radius = 0.055f, SubstanceState carries = SubstanceState.Gas, float maxPressureKpa = 1200f)
    {
        int a = AddOrFindNode(from);
        int b = AddOrFindNode(to);
        if (a == b) return -1;
        int idx = Segments.Count;
        Segments.Add(new ContinuousPipeSegment
        {
            NodeA = a,
            NodeB = b,
            Radius = Math.Clamp(radius, 0.015f, 0.35f),
            Carries = carries,
            MaxPressureKpa = MathF.Max(150f, maxPressureKpa),
            Ruptured = false
        });
        Revision++;
        return idx;
    }

    /// <summary>Advances pressure-driven flow along all intact pipe segments with valve &amp; pump behavior.</summary>
    public void StepFlow(float dt)
    {
        if (dt <= 0f || Segments.Count == 0) return;
        float clampedDt = Math.Clamp(dt, 0.001f, 0.1f);

        for (int i = 0; i < Segments.Count; i++)
        {
            var seg = Segments[i];
            if (seg.Ruptured || (uint)seg.NodeA >= (uint)Nodes.Count || (uint)seg.NodeB >= (uint)Nodes.Count) continue;
            var a = Nodes[seg.NodeA];
            var b = Nodes[seg.NodeB];

            if (a.PressureKpa > seg.MaxPressureKpa || b.PressureKpa > seg.MaxPressureKpa)
            {
                seg.Ruptured = true;
                Segments[i] = seg;
                a.PressureKpa *= 0.25f;
                b.PressureKpa *= 0.25f;
                Revision++;
                continue;
            }

            if (!a.ValveOpen || !b.ValveOpen) continue;

            float len = MathF.Max(0.1f, Vector3.Distance(a.Position, b.Position));
            float conductance = (seg.Radius * seg.Radius * 1800f) / len;
            float driveA = a.PressureKpa + a.PumpBoostKpa;
            float driveB = b.PressureKpa;
            float dp = driveA - driveB;

            float transfer = dp * Math.Clamp(conductance * clampedDt, 0f, 0.45f);
            float volRatioA = 1f / MathF.Max(1f, a.VolumeLiters);
            float volRatioB = 1f / MathF.Max(1f, b.VolumeLiters);
            float scale = 2f / (volRatioA + volRatioB);

            a.PressureKpa = MathF.Max(0f, a.PressureKpa - transfer * volRatioA * scale * 0.5f);
            b.PressureKpa = MathF.Max(0f, b.PressureKpa + transfer * volRatioB * scale * 0.5f);
            float avgT = (a.TemperatureK + b.TemperatureK) * 0.5f;
            a.TemperatureK = float.Lerp(a.TemperatureK, avgT, Math.Clamp(clampedDt * 0.5f, 0f, 1f));
            b.TemperatureK = float.Lerp(b.TemperatureK, avgT, Math.Clamp(clampedDt * 0.5f, 0f, 1f));
        }
    }

    public CraftMeshData BuildMesh(int totalMaterialSlots = 6)
    {
        var data = new CraftMeshData();
        int slots = Math.Max(1, totalMaterialSlots);
        for (int i = 0; i < Segments.Count; i++)
        {
            var seg = Segments[i];
            if ((uint)seg.NodeA >= (uint)Nodes.Count || (uint)seg.NodeB >= (uint)Nodes.Count) continue;
            Vector3 pa = Nodes[seg.NodeA].Position, pb = Nodes[seg.NodeB].Position;
            Vector3 diff = pb - pa;
            float len = diff.Length();
            if (len < 1e-4f) continue;

            Vector3 dir = diff / len;
            Vector3 refUp = MathF.Abs(dir.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 right = Vector3.Normalize(Vector3.Cross(refUp, dir));
            Vector3 up = Vector3.Normalize(Vector3.Cross(dir, right));

            int slot = seg.Carries switch
            {
                SubstanceState.Gas => 2,
                SubstanceState.Liquid => 3,
                _ => 4
            };
            Vector2 uv1 = new((slot + 0.5f) / slots, 0.5f);
            Vector4 col = seg.Ruptured ? new Vector4(0.65f, 0.25f, 0.22f, 1f) : Vector4.One;
            ProceduralTrackAssembly.AddOrientedBox(data, (pa + pb) * 0.5f, right, up, dir,
                new Vector3(seg.Radius * 2f, seg.Radius * 2f, len), col, uv1, 0f, seg.Radius * 2f);
        }
        return data;
    }
}
