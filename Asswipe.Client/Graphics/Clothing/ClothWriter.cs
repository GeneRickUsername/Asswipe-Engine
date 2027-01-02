using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Collects the triangles of cloth and lays their texture: round each limb with the seam behind, and from above where it is level, such as on a shoulder.
/// The pattern has the same size everywhere. On the map for dirt and wear, each limb has a place of its own.
/// </summary>
public sealed class ClothWriter(ClothBody body, SoftPart part)
{
    /// <param name="Skin">The place under it.</param>
    /// <param name="Mobility">Signed cloth vertex wind/sag mobility in [-1..1] (negative on inner lining faces so vertex wind moves outer &amp; inner layers in lockstep without clipping).</param>
    public readonly record struct Corner(Vector3 At, Vector3 Out, SkinPoint Skin, float Mobility = 0f);

    private const int Columns = 4, Rows = 2;
    private const int Level = 6;

    private readonly List<Vertex> _vertices = new();
    private readonly List<uint> _indices = new();
    private readonly Dictionary<(Vector3, Vector3, Vector2, Vector2, float), uint> _known = new();

    public void Triangle(in Corner a, in Corner b, in Corner c)
    {
        var middle = SkinPoint.Between(SkinPoint.Between(a.Skin, b.Skin, 0.5f), c.Skin, 1f / 3f);
        var limb = part.Kind == SoftKind.Shirt && middle.Arm <= 0.5f && middle.At.Y < body.Waist ? Limb.Torso : body.LimbAt(middle);
        bool level = limb is Limb.Torso or Limb.Head && MathF.Abs(middle.Out.Y) > 0.75f;
        if (level)
        {
            Put(a, limb, true, 0f);
            Put(b, limb, true, 0f);
            Put(c, limb, true, 0f);
            return;
        }
        float ta = Turn(a, limb), tb = Turn(b, limb), tc = Turn(c, limb);
        // A triangle across the seam goes on past the end of the pattern instead of back through all of it.
        float most = MathF.Max(ta, MathF.Max(tb, tc));
        if (most - MathF.Min(ta, MathF.Min(tb, tc)) > MathF.PI)
        {
            if (most - ta > MathF.PI) ta += MathF.Tau;
            if (most - tb > MathF.PI) tb += MathF.Tau;
            if (most - tc > MathF.PI) tc += MathF.Tau;
        }
        Put(a, limb, false, ta);
        Put(b, limb, false, tb);
        Put(c, limb, false, tc);
    }

    private float Turn(in Corner c, Limb limb)
    {
        var away = c.At - body.Axis(limb, c.At.Y);
        return MathF.Atan2(away.X, away.Z);
    }

    private static float Girth(Limb limb) => limb switch
    {
        Limb.Torso => 0.15f,
        Limb.LeftArm or Limb.RightArm => 0.055f,
        Limb.Head => 0.1f,
        _ => 0.085f
    };

    private void Put(in Corner c, Limb limb, bool level, float turn)
    {
        var place = level ? new Vector2(c.At.X - body.Middle.X, c.At.Z - body.Middle.Z) : new Vector2(turn * Girth(limb), -c.At.Y);
        // The room that each has on the map: 3/2 turns round, and as high as anyone is.
        var local = level
            ? new Vector2(place.X + 0.5f, place.Y + 0.5f)
            : new Vector2((turn + MathF.PI) / (3f * MathF.PI), c.At.Y / 2.5f);
        int cell = level ? Level : (int)limb;
        var on = new Vector2((cell % Columns + Math.Clamp(local.X, 0.01f, 0.99f)) / Columns, (cell / Columns + Math.Clamp(local.Y, 0.01f, 0.99f)) / Rows);
        var vertex = new Vertex
        {
            Position = c.At,
            Normal = c.Out.LengthSquared() > 1e-10f ? Vector3.Normalize(c.Out) : Vector3.UnitY,
            UV0 = on,
            Color = new Vector4(1f, 1f, 1f, c.Mobility),
            BoneIndices = c.Skin.Pull.Bones,
            BoneWeights = c.Skin.Pull.Weights,
            UV1 = Vertex.SlotUv(0, 1),
            UV2 = place * part.Pattern,
        };
        if (!_known.TryGetValue((vertex.Position, vertex.Normal, vertex.UV0, vertex.UV2, c.Mobility), out uint at))
        {
            _known[(vertex.Position, vertex.Normal, vertex.UV0, vertex.UV2, c.Mobility)] = at = (uint)_vertices.Count;
            _vertices.Add(vertex);
        }
        _indices.Add(at);
    }

    public MeshData Done() => new(_vertices.ToArray(), _indices.ToArray(), body.Bones);
}
