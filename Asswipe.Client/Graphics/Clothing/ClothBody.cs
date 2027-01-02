using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Which limb a place on a body belongs to.</summary>
public enum Limb : byte { Torso, LeftArm, RightArm, LeftLeg, RightLeg, Head }

/// <summary>The bones that move a point, as many as a <see cref="Vertex"/> has room for.</summary>
public readonly record struct Pull(Vector4D<uint> Bones, Vector4 Weights)
{
    public static Pull Between(in Pull a, in Pull b, float t)
    {
        Span<(uint Bone, float Weight)> sum = stackalloc (uint, float)[8];
        int count = 0;
        for (int i = 0; i < 8; i++)
        {
            var from = i < 4 ? a : b;
            float weight = from.Weights[i & 3] * (i < 4 ? 1f - t : t);
            uint bone = from.Bones[i & 3];
            if (weight <= 0f) continue;
            int at = 0;
            while (at < count && sum[at].Bone != bone) at++;
            if (at == count) sum[count++] = (bone, 0f);
            sum[at].Weight += weight;
        }
        for (int i = 1; i < count; i++)
            for (int j = i; j > 0 && sum[j].Weight > sum[j - 1].Weight; j--) (sum[j], sum[j - 1]) = (sum[j - 1], sum[j]);
        float all = 0f;
        for (int i = 0; i < Math.Min(4, count); i++) all += sum[i].Weight;
        if (all <= 0f) return a;
        var bones = new Vector4D<uint>(0, 0, 0, 0);
        var weights = Vector4.Zero;
        for (int i = 0; i < Math.Min(4, count); i++)
        {
            weights[i] = sum[i].Weight / all;
            bones = i switch { 0 => bones with { X = sum[i].Bone }, 1 => bones with { Y = sum[i].Bone }, 2 => bones with { Z = sum[i].Bone }, _ => bones with { W = sum[i].Bone } };
        }
        return new Pull(bones, weights);
    }
}

/// <summary>A point of the skin: where it is in the rest pose, which way is out, what moves it, and how much of it is arm, leg and head.</summary>
public readonly record struct SkinPoint(Vector3 At, Vector3 Out, Pull Pull, float LeftArm, float RightArm, float LeftLeg, float RightLeg, float Head)
{
    public float Arm => LeftArm + RightArm;

    public static SkinPoint Between(in SkinPoint a, in SkinPoint b, float t)
    {
        var n = Vector3.Lerp(a.Out, b.Out, t);
        return new SkinPoint(Vector3.Lerp(a.At, b.At, t), n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : a.Out, Pull.Between(a.Pull, b.Pull, t),
            float.Lerp(a.LeftArm, b.LeftArm, t), float.Lerp(a.RightArm, b.RightArm, t), float.Lerp(a.LeftLeg, b.LeftLeg, t), float.Lerp(a.RightLeg, b.RightLeg, t),
            float.Lerp(a.Head, b.Head, t));
    }
}

/// <summary>A body as a tailor sees it: one fine closed skin without texture seams, and the places that clothes are measured from.</summary>
public sealed class ClothBody
{
    public readonly List<SkinPoint> Points = new();
    public readonly List<(int A, int B, int C)> Triangles = new();
    public readonly ClothFitPrototype Fit;
    public AssimpSkeletonData Bones { get; }

    /// <summary>The joints of each limb from the body out, in the rest pose.</summary>
    public readonly Dictionary<Limb, Vector3[]> Joints = new();
    public float Waist { get; private set; }
    public float Crotch { get; private set; }
    public float Ankle { get; private set; }
    public float NeckBase { get; private set; }
    public Vector3 Face { get; private set; }
    /// <summary>The smallest box round the upper head, which helmets are made over.</summary>
    public Vector3 HeadLow { get; private set; }
    public Vector3 HeadHigh { get; private set; }
    public Vector3 HeadMiddle => (HeadLow + HeadHigh) * 0.5f;
    /// <summary>The line that goes up through the middle of the body, seen from above.</summary>
    public Vector3 Middle { get; private set; }

    private readonly Dictionary<uint, Limb> _limbs = new();

    private ClothBody(ClothFitPrototype fit, AssimpSkeletonData bones) => (Fit, Bones) = (fit, bones);

    /// <summary>Null for a body that doesn't have the bones that the fit names.</summary>
    public static ClothBody? From(Vertex[] vertices, uint[] indices, AssimpSkeletonData bones, ClothFitPrototype fit)
    {
        var body = new ClothBody(fit, bones);
        if (!body.FindLimbs()) return null;
        body.Weld(vertices, indices);
        body.DropBits();
        if (body.Triangles.Count == 0) return null;
        body.PointOut();
        body.Refine(fit.Grain);
        body.Measure();
        return body;
    }

    public bool Has(string bone) => Bones.BoneInfo.ContainsKey(bone);

    /// <summary>From a bone's own space to the body's, in the rest pose.</summary>
    public Matrix4x4 Rest(string bone) => Bones.BoneInfo.TryGetValue(bone, out var b) && Matrix4x4.Invert(b.InvBindPose, out var at) ? at : Matrix4x4.Identity;

    /// <summary>Which way a bone is turned in the rest pose, without its size.</summary>
    public Quaternion RestTurn(string bone) => BoneColliderMath.ExtractRotation(Wide(Rest(bone)));

    private static Matrix4X4<double> Wide(in Matrix4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

    public Limb LimbOf(string bone) => Bones.BoneInfo.TryGetValue(bone, out var b) ? _limbs.GetValueOrDefault(b.Index) : Limb.Torso;

    private bool FindLimbs()
    {
        var named = new (Limb Limb, List<string> Names)[]
        {
            (Limb.LeftArm, Fit.LeftArm), (Limb.RightArm, Fit.RightArm), (Limb.LeftLeg, Fit.LeftLeg), (Limb.RightLeg, Fit.RightLeg), (Limb.Head, [Fit.Neck, Fit.Head])
        };
        foreach (var (limb, names) in named)
        {
            if (names.Count < 2 || !names.All(Has)) return false;
            Joints[limb] = names.Select(n => Rest(n).Translation).ToArray();
            foreach (string name in names) _limbs[Bones.BoneInfo[name].Index] = limb;
        }
        if (!Has(Fit.Hips) || !Has(Fit.Spine)) return false;
        Hang(Bones.RootNode, Limb.Torso);
        return true;
    }

    /// <summary>Fingers, toes and jaws go with what they hang from.</summary>
    private void Hang(AssimpNodeData node, Limb from)
    {
        if (Bones.BoneInfo.TryGetValue(node.Name, out var bone))
        {
            if (_limbs.TryGetValue(bone.Index, out var own)) from = own;
            else if (from != Limb.Torso) _limbs[bone.Index] = from;
        }
        foreach (var child in node.Children) Hang(child, from);
    }

    private void Weld(Vertex[] vertices, uint[] indices)
    {
        var known = new Dictionary<(int, int, int), int>();
        var at = new int[vertices.Length];
        Span<float> share = stackalloc float[6];
        for (int i = 0; i < vertices.Length; i++)
        {
            ref readonly var v = ref vertices[i];
            var place = ((int)MathF.Round(v.Position.X * 5000f), (int)MathF.Round(v.Position.Y * 5000f), (int)MathF.Round(v.Position.Z * 5000f));
            if (known.TryGetValue(place, out at[i])) continue;
            share.Clear();
            for (int k = 0; k < 4; k++)
                share[(int)_limbs.GetValueOrDefault(v.BoneIndices[k])] += v.BoneWeights[k];
            known[place] = at[i] = Points.Count;
            Points.Add(new SkinPoint(v.Position, v.Normal, new Pull(v.BoneIndices, v.BoneWeights), share[(int)Limb.LeftArm], share[(int)Limb.RightArm],
                share[(int)Limb.LeftLeg], share[(int)Limb.RightLeg], share[(int)Limb.Head]));
        }
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = at[indices[i]], b = at[indices[i + 1]], c = at[indices[i + 2]];
            if (a != b && b != c && c != a) Triangles.Add((a, b, c));
        }
    }

    /// <summary>Eyes and teeth are not skin: only what hangs together with the biggest piece stays.</summary>
    private void DropBits()
    {
        var root = Enumerable.Range(0, Points.Count).ToArray();
        int Find(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
        foreach (var (a, b, c) in Triangles) { root[Find(a)] = Find(b); root[Find(b)] = Find(c); }
        if (Triangles.Count == 0) return;
        var sizes = Triangles.GroupBy(t => Find(t.A)).ToDictionary(g => g.Key, g => g.Count());
        int most = sizes.MaxBy(s => s.Value).Key;
        Triangles.RemoveAll(t => Find(t.A) != most);
        // Compact Points to drop detached eye/teeth/bit vertices so Measure(), SkinUnder(), and PlaceAt() never pick orphans!
        var remap = new int[Points.Count];
        Array.Fill(remap, -1);
        var kept = new List<SkinPoint>(Points.Count);
        int Keep(int idx)
        {
            if (remap[idx] < 0) { remap[idx] = kept.Count; kept.Add(Points[idx]); }
            return remap[idx];
        }
        for (int i = 0; i < Triangles.Count; i++)
        {
            var (a, b, c) = Triangles[i];
            Triangles[i] = (Keep(a), Keep(b), Keep(c));
        }
        Points.Clear();
        Points.AddRange(kept);
    }

    private void PointOut()
    {
        var sums = Normals(Points.Select(p => p.At).ToList(), Triangles);
        for (int i = 0; i < Points.Count; i++) Points[i] = Points[i] with { Out = sums[i] };
    }

    /// <summary>The way out at each point, by the triangles around it.</summary>
    public static Vector3[] Normals(IReadOnlyList<Vector3> points, IEnumerable<(int A, int B, int C)> triangles)
    {
        var sums = new Vector3[points.Count];
        foreach (var (a, b, c) in triangles)
        {
            var n = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            sums[a] += n;
            sums[b] += n;
            sums[c] += n;
        }
        for (int i = 0; i < sums.Length; i++) sums[i] = sums[i].LengthSquared() > 1e-16f ? Vector3.Normalize(sums[i]) : Vector3.UnitY;
        return sums;
    }

    /// <summary>Halves every edge that is too long, on both sides of it alike, and rounds the new points out between their ends.</summary>
    private void Refine(float longest)
    {
        var middles = new Dictionary<(int, int), int>();
        for (int pass = 0; pass < 6; pass++)
        {
            middles.Clear();
            var next = new List<(int, int, int)>(Triangles.Count * 2);
            foreach (var (a, b, c) in Triangles)
            {
                int ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
                int cuts = (ab >= 0 ? 1 : 0) + (bc >= 0 ? 1 : 0) + (ca >= 0 ? 1 : 0);
                if (cuts == 0) next.Add((a, b, c));
                else if (cuts == 3) next.AddRange([(a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)]);
                // Turned so that the cut edge is a to b, or the whole one is c to a.
                else if (cuts == 1) One(ab >= 0 ? (a, b, c, ab) : bc >= 0 ? (b, c, a, bc) : (c, a, b, ca));
                else Two(ca < 0 ? (a, b, c, ab, bc) : ab < 0 ? (b, c, a, bc, ca) : (c, a, b, ca, ab));
            }
            bool done = middles.Values.All(m => m < 0);
            Triangles.Clear();
            Triangles.AddRange(next);
            if (done) return;

            void One((int A, int B, int C, int Ab) t) => next.AddRange([(t.A, t.Ab, t.C), (t.Ab, t.B, t.C)]);
            void Two((int A, int B, int C, int Ab, int Bc) t) => next.AddRange([(t.Ab, t.B, t.Bc), (t.A, t.Ab, t.Bc), (t.A, t.Bc, t.C)]);
        }

        int Middle(int a, int b)
        {
            var edge = a < b ? (a, b) : (b, a);
            if (middles.TryGetValue(edge, out int known)) return known;
            if (Vector3.Distance(Points[a].At, Points[b].At) <= longest) return middles[edge] = -1;
            var (p, q) = (Points[a], Points[b]);
            var half = SkinPoint.Between(p, q, 0.5f);
            // Onto the planes of both ends, and partly back (Phong tessellation).
            var onP = half.At - Vector3.Dot(half.At - p.At, p.Out) * p.Out;
            var onQ = half.At - Vector3.Dot(half.At - q.At, q.Out) * q.Out;
            Points.Add(half with { At = Vector3.Lerp(half.At, (onP + onQ) * 0.5f, 0.5f) });
            return middles[edge] = Points.Count - 1;
        }
    }

    private void Measure()
    {
        float hips = Rest(Fit.Hips).Translation.Y;
        Waist = float.Lerp(hips, Rest(Fit.Spine).Translation.Y, Fit.Waist);
        NeckBase = Joints[Limb.Head][0].Y;
        Ankle = (Joints[Limb.LeftLeg][^1].Y + Joints[Limb.RightLeg][^1].Y) * 0.5f;
        Crotch = Triangles.SelectMany(t => new[] { t.A, t.B, t.C }).Select(i => Points[i]).Where(p => MathF.Abs(p.At.X) < 0.015f && p.Arm < 0.1f)
            .Select(p => p.At.Y).DefaultIfEmpty(hips).Min();
        var head = Joints[Limb.Head][^1];
        float top = Points.Max(p => p.At.Y);
        Face = new Vector3(head.X, float.Lerp(head.Y, top, Fit.Face), head.Z);
        Middle = Rest(Fit.Spine).Translation;
        // Not the nose and the chin: a helmet goes over the skull.
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        float brow = float.Lerp(head.Y, top, Fit.Brow);
        foreach (var p in Points)
            if (p.At.Y >= brow) (low, high) = (Vector3.Min(low, p.At), Vector3.Max(high, p.At));
        (HeadLow, HeadHigh) = (low, high);
    }

    /// <summary>The middle of a limb at a height, and for the rest of the body the middle of that.</summary>
    public Vector3 Axis(Limb limb, float y)
    {
        if (limb is Limb.Torso or Limb.Head) return Middle with { Y = y };
        var joints = Joints[limb];
        for (int i = 0; i + 1 < joints.Length; i++)
        {
            var (a, b) = (joints[i], joints[i + 1]);
            if (y < b.Y && i + 2 < joints.Length || a.Y - b.Y < 1e-4f) continue;
            return Vector3.Lerp(a, b, Math.Clamp((a.Y - y) / (a.Y - b.Y), 0f, 1f)) with { Y = y };
        }
        return joints[^1] with { Y = y };
    }

    /// <summary>How far along a limb a point is, in meters from its first joint. Before that it is less than 0.</summary>
    public float Along(Limb limb, Vector3 at, out float whole)
    {
        var joints = Joints[limb];
        float best = float.MaxValue, along = 0f, before = 0f;
        for (int i = 0; i + 1 < joints.Length; i++)
        {
            var step = joints[i + 1] - joints[i];
            float length = step.Length(), t = length > 1e-5f ? Vector3.Dot(at - joints[i], step) / (length * length) : 0f;
            float held = Math.Clamp(t, i == 0 ? -1f : 0f, i + 2 == joints.Length ? 2f : 1f);
            float off = Vector3.DistanceSquared(at, joints[i] + step * held);
            if (off < best) (best, along) = (off, before + held * length);
            before += length;
        }
        whole = before;
        return along;
    }

    /// <summary>A corner of a mesh that was made for this body, as a point of its skin.</summary>
    public SkinPoint PointOf(in Vertex v)
    {
        Span<float> share = stackalloc float[6];
        share.Clear();
        for (int k = 0; k < 4; k++) share[(int)_limbs.GetValueOrDefault(v.BoneIndices[k])] += v.BoneWeights[k];
        return new SkinPoint(v.Position, v.Normal, new Pull(v.BoneIndices, v.BoneWeights), share[1], share[2], share[3], share[4], share[5]);
    }

    /// <summary>Moved by one bone alone.</summary>
    public Pull Only(string bone) => new(new(Bones.BoneInfo.TryGetValue(bone, out var b) ? b.Index : 0u, 0, 0, 0), Vector4.UnitX);

    public Limb LimbAt(in SkinPoint p)
    {
        if (p.LeftArm > 0.5f) return Limb.LeftArm;
        if (p.RightArm > 0.5f) return Limb.RightArm;
        if (p.At.Y > NeckBase) return Limb.Head;
        if (p.At.Y >= Crotch) return Limb.Torso;
        return p.At.X >= Middle.X == Joints[Limb.LeftLeg][0].X >= Middle.X ? Limb.LeftLeg : Limb.RightLeg;
    }
}
