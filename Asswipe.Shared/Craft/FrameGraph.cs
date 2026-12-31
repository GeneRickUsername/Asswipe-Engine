using System.Numerics;

namespace Asswipe.Shared.Craft;

public enum BeamProfile : byte
{
    RoundTube = 0,
    SquareTruss = 1,
    IBeam = 2,
    GrabRail = 3,
    LadderRail = 4
}

public struct FrameNode
{
    public Vector3 Position;
    public bool Anchored;

    public FrameNode(Vector3 position, bool anchored = false)
    {
        Position = position;
        Anchored = anchored;
    }
}

public struct FrameBeam
{
    public int NodeA;
    public int NodeB;
    public float Radius;
    public BeamProfile Profile;
    public int MaterialSlot;
    public HullMaterialKind Material;
    public bool Climbable;
}

/// <summary>
/// Continuous point-to-point structural frame, pole, truss, roll-cage, and grab-rail graph.
/// Used both in the Factory Floor editor and in-game via <c>FrameBundle</c> (replaces voxel <c>BlockGrid</c> poles/frames).
/// </summary>
public sealed class FrameGraph
{
    public List<FrameNode> Nodes { get; set; } = new();
    public List<FrameBeam> Beams { get; set; } = new();
    public int Revision { get; set; } = 1;

    public void MarkDirty() => Revision++;

    public int AddOrFindNode(Vector3 position, float weldRadius = 0.02f, bool anchored = false)
    {
        float r2 = weldRadius * weldRadius;
        for (int i = 0; i < Nodes.Count; i++)
        {
            if (Vector3.DistanceSquared(Nodes[i].Position, position) <= r2)
            {
                if (anchored && !Nodes[i].Anchored) Nodes[i] = new FrameNode(Nodes[i].Position, true);
                return i;
            }
        }
        int idx = Nodes.Count;
        Nodes.Add(new FrameNode(position, anchored));
        Revision++;
        return idx;
    }

    public int AddBeam(Vector3 from, Vector3 to, float radius = 0.045f, BeamProfile profile = BeamProfile.RoundTube,
        HullMaterialKind material = HullMaterialKind.StructuralSteel, int materialSlot = 0, bool climbable = true)
    {
        int a = AddOrFindNode(from);
        int b = AddOrFindNode(to);
        if (a == b) return -1;
        for (int i = 0; i < Beams.Count; i++)
        {
            if ((Beams[i].NodeA == a && Beams[i].NodeB == b) || (Beams[i].NodeA == b && Beams[i].NodeB == a))
                return i;
        }
        int idx = Beams.Count;
        Beams.Add(new FrameBeam
        {
            NodeA = a,
            NodeB = b,
            Radius = Math.Clamp(radius, 0.012f, 0.35f),
            Profile = profile,
            Material = material,
            MaterialSlot = materialSlot,
            Climbable = climbable
        });
        Revision++;
        return idx;
    }

    /// <summary>Builds a box chassis frame between <paramref name="min"/> and <paramref name="max"/> (starter chassis for in-game FrameBundle or Factory Floor).</summary>
    public static FrameGraph CreateChassisBox(Vector3 min, Vector3 max, float radius = 0.05f, BeamProfile profile = BeamProfile.SquareTruss)
    {
        var g = new FrameGraph();
        Vector3[] c =
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z),
            new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)
        ];
        // Bottom & top loops + 4 vertical posts
        for (int i = 0; i < 4; i++)
        {
            g.AddBeam(c[i], c[(i + 1) % 4], radius, profile);
            g.AddBeam(c[4 + i], c[4 + (i + 1) % 4], radius, profile);
            g.AddBeam(c[i], c[4 + i], radius, profile);
        }
        return g;
    }

    public void ComputeMassProperties(out float massKg, out Vector3 centerOfMass)
    {
        massKg = 0f;
        Vector3 weighted = Vector3.Zero;
        for (int i = 0; i < Beams.Count; i++)
        {
            var b = Beams[i];
            if ((uint)b.NodeA >= (uint)Nodes.Count || (uint)b.NodeB >= (uint)Nodes.Count) continue;
            Vector3 pa = Nodes[b.NodeA].Position, pb = Nodes[b.NodeB].Position;
            float len = Vector3.Distance(pa, pb);
            if (len < 1e-4f) continue;
            // Hollow structural tube (~25% cross-section fill)
            float area = MathF.PI * b.Radius * b.Radius * 0.28f;
            float m = area * len * HullMaterials.SpecOf(b.Material).DensityKgPerM3;
            massKg += m;
            weighted += ((pa + pb) * 0.5f) * m;
        }
        centerOfMass = massKg > 1e-4f ? weighted / massKg : Vector3.Zero;
    }

    /// <summary>Tessellates all continuous beams with uniform metric UV2 (metres along beam &amp; circumference), colliders, and climbable rail edges.</summary>
    public CraftMeshData BuildMesh(int totalMaterialSlots = 1)
    {
        var data = new CraftMeshData();
        int slots = Math.Max(1, totalMaterialSlots);

        for (int bi = 0; bi < Beams.Count; bi++)
        {
            var b = Beams[bi];
            if ((uint)b.NodeA >= (uint)Nodes.Count || (uint)b.NodeB >= (uint)Nodes.Count) continue;
            Vector3 pa = Nodes[b.NodeA].Position;
            Vector3 pb = Nodes[b.NodeB].Position;
            Vector3 span = pb - pa;
            float len = span.Length();
            if (len < 1e-4f) continue;
            Vector3 axis = span / len;

            Vector3 refAxis = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 right = Vector3.Normalize(Vector3.Cross(refAxis, axis));
            Vector3 up = Vector3.Normalize(Vector3.Cross(axis, right));

            int sides = b.Profile is BeamProfile.SquareTruss or BeamProfile.IBeam ? 4 : 8;
            float angleOff = sides == 4 ? MathF.PI * 0.25f : 0f;
            float tile = MathF.Max(0.1f, HullMaterials.SpecOf(b.Material).DetailTileMetres);
            float circum = MathF.Tau * b.Radius;
            Vector2 uv1 = new Vector2((Math.Clamp(b.MaterialSlot, 0, slots - 1) + 0.5f) / slots, 0f);

            for (int s = 0; s < sides; s++)
            {
                float a0 = angleOff + s / (float)sides * MathF.Tau;
                float a1 = angleOff + (s + 1) / (float)sides * MathF.Tau;
                Vector3 d0 = right * MathF.Cos(a0) + up * MathF.Sin(a0);
                Vector3 d1 = right * MathF.Cos(a1) + up * MathF.Sin(a1);
                Vector3 p00 = pa + d0 * b.Radius;
                Vector3 p01 = pa + d1 * b.Radius;
                Vector3 p11 = pb + d1 * b.Radius;
                Vector3 p10 = pb + d0 * b.Radius;

                Vector3 faceN = Vector3.Normalize(Vector3.Cross(p10 - p00, p01 - p00));
                bool flat = sides <= 4;
                Vector3 n0 = flat ? faceN : d0;
                Vector3 n1 = flat ? faceN : d1;

                float uCirc0 = (s / (float)sides) * circum / tile;
                float uCirc1 = ((s + 1) / (float)sides) * circum / tile;
                float vLen = len / tile;

                uint start = (uint)data.SolidVertices.Count;
                data.SolidVertices.Add(new CraftMeshVertex { Position = p00, Normal = n0, UV0 = new(0f, 0f), Color = Vector4.One, UV1 = uv1, UV2 = new(uCirc0, 0f) });
                data.SolidVertices.Add(new CraftMeshVertex { Position = p10, Normal = n0, UV0 = new(0f, 1f), Color = Vector4.One, UV1 = uv1, UV2 = new(uCirc0, vLen) });
                data.SolidVertices.Add(new CraftMeshVertex { Position = p11, Normal = n1, UV0 = new(1f, 1f), Color = Vector4.One, UV1 = uv1, UV2 = new(uCirc1, vLen) });
                data.SolidVertices.Add(new CraftMeshVertex { Position = p01, Normal = n1, UV0 = new(1f, 0f), Color = Vector4.One, UV1 = uv1, UV2 = new(uCirc1, 0f) });

                data.SolidIndices.Add(start); data.SolidIndices.Add(start + 1); data.SolidIndices.Add(start + 2);
                data.SolidIndices.Add(start); data.SolidIndices.Add(start + 2); data.SolidIndices.Add(start + 3);
            }

            var rotMat = new Matrix4x4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                axis.X, axis.Y, axis.Z, 0f,
                0f, 0f, 0f, 1f);
            Quaternion rot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotMat));
            float dia = b.Radius * 2f;
            data.Colliders.Add(new CraftColliderSlab((pa + pb) * 0.5f, rot, new Vector3(dia, dia, len), bi, HullSectorKind.Solid));

            if (b.Climbable)
                data.RimEdges.Add(new CraftRimEdge(pa, pb, up, bi, HullSectorKind.Open));
        }

        return data;
    }
}
