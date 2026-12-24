using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>The bones that a point of skin follows, at most four.</summary>
public readonly record struct BoneShares(Vector4D<uint> Bones, Vector4 Weights)
{
    /// <summary>The four strongest of several, each counted by its share.</summary>
    public static BoneShares Mix(ReadOnlySpan<(BoneShares Of, float Share)> parts)
    {
        Span<(uint Bone, float Weight)> all = stackalloc (uint, float)[parts.Length * 4];
        int count = 0;
        foreach (var (of, share) in parts)
            for (int i = 0; i < 4; i++)
            {
                float weight = of.Weights[i] * share;
                if (weight <= 0f) continue;
                uint bone = i switch { 0 => of.Bones.X, 1 => of.Bones.Y, 2 => of.Bones.Z, _ => of.Bones.W };
                int at = 0;
                while (at < count && all[at].Bone != bone) at++;
                if (at == count) all[count++] = (bone, weight);
                else all[at].Weight += weight;
            }
        all = all[..count];
        all.Sort((a, b) => b.Weight.CompareTo(a.Weight));
        if (count > 4) all = all[..4];
        float sum = 0f;
        foreach (var (_, weight) in all) sum += weight;
        if (sum <= 0f) return default;
        var (bones, weights) = (new uint[4], Vector4.Zero);
        for (int i = 0; i < all.Length; i++) (bones[i], weights[i]) = (all[i].Bone, all[i].Weight / sum);
        return new BoneShares(new Vector4D<uint>(bones[0], bones[1], bones[2], bones[3]), weights);
    }

    public BoneShares From(uint first) => this with { Bones = Bones + new Vector4D<uint>(first) };
}
