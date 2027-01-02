using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Hair and fur on clothes, drawn the way that creatures' are: locks of hair on a crest, and a coat of fur on anything else.</summary>
public static class ClothHair
{
    private const int Segments = 6;
    private const float LockWidth = 0.026f, LocksPerMeter = 700f;

    public static bool HasFur(SoftPart part) => part.Fur > 0.001f && part.Kind is not (SoftKind.Crest or SoftKind.Scabbard or SoftKind.Holster);
    public static bool HasHair(SoftPart part) => part.Kind == SoftKind.Crest && part.Hair > 0f;

    // =====================================================================================================
    // Fur
    // =====================================================================================================

    /// <summary>The fur would stay where it is when the cloth flutters, so that is held still. Its inside stays marked as one.</summary>
    public static void Hold(MeshData cloth)
    {
        for (int i = 0; i < cloth.Vertices.Length; i++) cloth.Vertices[i].Color.W = cloth.Vertices[i].Color.W is var w && float.IsNegative(w) ? -1e-5f : 0f;
    }

    /// <summary>The outside of a piece, which the fur grows on.</summary>
    public static MeshData Coat(MeshData cloth)
    {
        var outside = new List<uint>();
        for (int i = 0; i + 2 < cloth.Indices.Length; i += 3)
            if (cloth.Vertices[cloth.Indices[i]].Color.W >= 0f) outside.AddRange(cloth.Indices.AsSpan(i, 3));
        return new MeshData(cloth.Vertices.Select(v => v with { Color = v.Color with { W = 1f } }).ToArray(), outside.ToArray(), cloth.Skeleton);
    }

    public static FurComponent FurOf(SoftPart part, uint mesh) => new()
    {
        Length = part.Fur, Density = 170f, Clumpiness = 0.75f, Droop = Math.Clamp(part.FurLies, 0f, 1f), Thickness = 0.92f, MaxShells = 18,
        TipColor = Vector3.Min(part.Color * 1.5f + new Vector3(0.02f), Vector3.One), TipMix = 0.35f, FurMeshId = mesh
    };

    // =====================================================================================================
    // Hair
    // =====================================================================================================

    /// <summary>Locks that stand up all along a crest, in rows from one side to the other. At its end they hang down.</summary>
    public static MeshData Crest(ClothBody body, SoftPart part, ClothSurface under)
    {
        var arc = ClothCrest.ArcOf(body, part, under);
        var pull = body.Only(body.Fit.Head);
        var random = new Random(17);
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        float length = 0f;
        for (int s = 1; s < arc.Ways.Length; s++) length += Vector3.Distance(arc.Ways[s] * arc.Far[s], arc.Ways[s - 1] * arc.Far[s - 1]);
        int rows = Math.Max(3, (int)MathF.Round(part.CrestWidth / 0.008f)), each = Math.Max(4, (int)(length * LocksPerMeter * (0.35f + 0.65f * part.Hair) / 3f));
        for (int row = 0; row < rows; row++)
        {
            float across = row / (rows - 1f) * 2f - 1f;
            for (int i = 0; i < each; i++)
            {
                float along = (i + 0.5f + (Next() - 0.5f) * 0.8f) / each, tall = part.CrestHeight * (0.97f + 0.16f * Next());
                // Lower at both ends, as the comb is.
                tall *= 0.72f + 0.28f * MathF.Sqrt(MathF.Min(1f, MathF.Min(along, 1f - along) * 8f));
                var (way, far) = arc.At(along);
                var root = arc.Middle + way * (far + part.CrestGap - 0.002f) + arc.Side * (across * part.CrestWidth * 0.4f);
                // At both ends it leans outward, so that it covers the end of the comb in it.
                float end = MathF.Max(0f, 1f - along / 0.08f) - MathF.Max(0f, 1f - (1f - along) / 0.08f);
                var lean = way + arc.Side * (across * 0.12f + (Next() - 0.5f) * 0.1f) + Vector3.Cross(way, arc.Side) * (end * 0.5f);
                Lock(root, _ => lean, tall, MathF.Abs(across) < 0.4f, across, way, (Next() - 0.5f) * 0.9f, 0.1f);
            }
        }
        if (part.HairTail > 0.01f)
        {
            int count = Math.Max(rows * 3, (int)(rows * 12 * part.Hair));
            for (int i = 0; i < count; i++)
            {
                float across = Next() * 2f - 1f, high = Next();
                var (way, far) = arc.At(1f - Next() * 0.06f);
                var behind = Vector3.Normalize(Vector3.Cross(arc.Side, way));
                if (behind.Y > 0f) behind = -behind;
                var root = arc.Middle + way * (far + part.CrestGap + part.CrestHeight * 0.75f * high) + arc.Side * (across * part.CrestWidth * 0.4f);
                // It falls over, and then hangs straight down.
                Lock(root, t => Vector3.Lerp(behind + way * 0.25f, -Vector3.UnitY + way * 0.06f, MathF.Min(1f, t * 2.2f)), part.HairTail * (0.8f + 0.3f * Next()), i % 3 == 0, across, way, (Next() - 0.5f) * 0.9f, 0.7f);
            }
        }
        return new MeshData(vertices.ToArray(), indices.ToArray(), body.Bones);

        float Next() => (float)random.NextDouble();

        // A ribbon with its flat side to the left or right, or to the front for those in the middle.
        void Lock(Vector3 at, Func<float, Vector3> heading, float tall, bool crosswise, float across, Vector3 up, float twist, float loose)
        {
            uint first = (uint)vertices.Count;
            float seed = Next(), shade = 0.85f + 0.3f * Next();
            for (int s = 0; s <= Segments; s++)
            {
                float v = s / (float)Segments;
                var go = Vector3.Normalize(heading(v));
                if (s > 0) at += go * (tall / Segments);
                var flat = Vector3.Normalize(Vector3.Cross(arc.Side, go));
                var wide = Vector3.Normalize(Vector3.Transform(crosswise ? arc.Side : flat, Quaternion.CreateFromAxisAngle(go, twist)));
                float half = (crosswise ? MathF.Min(LockWidth, part.CrestWidth * 0.6f) : LockWidth) * 0.5f * (1f - 0.25f * v * v);
                var face = Vector3.Cross(wide, go);
                // Lit as one thing that is round on top, and not as many ribbons.
                var lit = Vector3.Normalize(arc.Side * (across * (1f - 0.5f * v)) + up * (0.25f + 0.5f * v) + face * 0.15f);
                for (int k = -1; k <= 1; k++)
                    vertices.Add(new Vertex
                    {
                        Position = at + wide * (half * k), Normal = lit, UV0 = new Vector2(k * 0.5f + 0.5f, v), Color = new Vector4(shade, shade, shade, v * v * loose),
                        BoneIndices = pull.Bones, BoneWeights = pull.Weights, UV1 = new Vector2(seed, 0f), UV2 = new Vector2(0f, 0.55f + 0.45f * v)
                    });
                if (s == Segments) continue;
                uint r = first + (uint)s * 3;
                indices.AddRange([r, r + 3, r + 1, r + 1, r + 3, r + 4, r + 1, r + 4, r + 2, r + 2, r + 4, r + 5]);
            }
        }
    }

    public static HairCardsComponent HairOf(SoftPart part, uint mesh) => new()
    {
        Preset = HairCardPreset.Mane, Curl = 0.05f, RootColor = part.Accent * 0.6f, TipColor = part.Color, HairMeshId = mesh,
        // It isn't made again from the mesh that it is on.
        BuiltSignature = ulong.MaxValue
    };

    /// <summary>The wearer's own hair with something over it: whatever would stick out through that is pressed down under it.</summary>
    public static MeshData Pressed(ClothBody body, MeshData hair, IEnumerable<MeshData> over)
    {
        const float reach = 0.6f, room = 0.008f;
        var cover = new ClothSurface(body, over, 0f);
        var vertices = hair.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++)
        {
            var away = vertices[i].Position - body.HeadMiddle;
            float far = away.Length();
            if (far < 1e-3f) continue;
            away /= far;
            if (!cover.Cast(body.HeadMiddle + away * reach, -away, reach, null, out var on, out _) || cover.Bare) continue;
            far = MathF.Min(far, Vector3.Distance(on.At, body.HeadMiddle) - room);
            vertices[i].Position = body.HeadMiddle + away * far;
            // Wind doesn't get to it there.
            vertices[i].Color.W = 0f;
        }
        return new MeshData(vertices, hair.Indices, hair.Skeleton);
    }
}
