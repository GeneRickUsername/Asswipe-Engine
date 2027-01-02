using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>The soft parts of one garment. Some lie on others, so those are made first, and a change to one below also makes what is on it again.</summary>
/// <param name="beneath">What else is worn under this garment, which it all lies on too.</param>
/// <param name="made">Meshes that were made already, by their key.</param>
public sealed class ClothOutfit(ClothBody body, IReadOnlyCollection<SoftPart> parts, int layer, IReadOnlyCollection<ClothOutfit>? beneath = null, Dictionary<string, MeshData>? made = null)
{
    private readonly Dictionary<string, MeshData> _made = made ?? new();
    private readonly Dictionary<SoftPart, string> _keys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, ClothSurface> _surfaces = new();

    /// <summary>0 is cut from the body. Everything else lies on what is lower.</summary>
    public static int Rank(SoftPart part) => part.Kind is SoftKind.Crest or SoftKind.Collar or SoftKind.Panel or SoftKind.Band or SoftKind.Belt or SoftKind.Cape or SoftKind.Mask or SoftKind.Bandolier ? Math.Clamp((int)MathF.Round(part.Stack), 1, 9) : 0;

    private IEnumerable<SoftPart> Below(int rank) => parts.Where(p => Rank(p) < rank && p.Kind is not (SoftKind.Scabbard or SoftKind.Holster));

    /// <summary>What another garment can lie on. Not a collar or cape, since those drape over what is worn with them.</summary>
    private IEnumerable<SoftPart> Ground => Below(int.MaxValue).Where(p => p.Kind is not (SoftKind.Collar or SoftKind.Crest or SoftKind.Cape));

    /// <summary>Which place on the body is on the ground when nobody wears it. Nothing: it lies flat, since it is neither a helmet nor a shoe.</summary>
    public Vector3? Stands => parts.Any(p => p.Kind == SoftKind.Shoe) ? body.Middle with { Y = 0f }
        : parts.Any(p => SoftPart.IsStiff(p.Kind)) ? body.HeadMiddle with { Y = body.HeadLow.Y - 0.1f } : null;

    /// <summary>Names the shape of a part where it is. Two with the same name have the same mesh.</summary>
    public string KeyOf(SoftPart part)
    {
        if (_keys.TryGetValue(part, out string? known)) return known;
        var on = Below(Rank(part)).Select(p => ClothKey.Of(p, layer)).Concat((beneath ?? []).SelectMany(o => o.Ground.Select(o.KeyOf)));
        string all = string.Join('|', on.Order(StringComparer.Ordinal).Prepend(ClothKey.Of(part, layer)));
        return _keys[part] = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(all)));
    }

    public MeshData Build(SoftPart part)
    {
        string key = KeyOf(part);
        if (_made.TryGetValue(key, out var known)) return known;
        var cloth = ClothMesh.Build(body, part, layer, UnderOf(part));
        if (ClothHair.HasFur(part)) ClothHair.Hold(cloth);
        return _made[key] = cloth;
    }

    /// <summary>The hair of a crest.</summary>
    public MeshData Hair(SoftPart part) => ClothHair.Crest(body, part, UnderOf(part)!);

    private ClothSurface? UnderOf(SoftPart part)
    {
        int rank = Rank(part);
        ClothSurface? under = null;
        if ((rank > 0 || beneath is { Count: > 0 }) && !_surfaces.TryGetValue(rank, out under))
            _surfaces[rank] = under = new ClothSurface(body, Below(rank).ToList().Select(Build).Concat((beneath ?? []).SelectMany(o => o.Ground.ToList().Select(o.Build))).ToList(),
                body.Fit.SkinGap + MathF.Max(0, layer) * body.Fit.LayerGap);
        return under;
    }
}
