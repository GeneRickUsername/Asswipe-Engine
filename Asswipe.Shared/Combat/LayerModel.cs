using System.Numerics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Combat;

/// <summary>
/// A hit's way through the layers of a body part, from the skin in. Pure, like <see cref="DamageModel"/>, which deals with
/// the armor in front.
/// <list type="bullet">
/// <item>A blow: each layer takes off its flat resist, takes some of the rest as harm, and passes on what remains.</item>
/// <item>A shot: the bullet formula says how much energy each layer costs it, and that energy is the harm. It goes through
/// the middle and out through the same layers, if it gets that far.</item>
/// <item>A worn layer resists and takes less. A layer with gaps can be missed by a hit no bigger than one.</item>
/// </list>
/// </summary>
public static class LayerModel
{
    /// <summary>A shot with less energy (J) than this has stopped.</summary>
    private const float Spent = 0.5f;
    /// <summary>A shot along a limb counts as at most this many times the way across.</summary>
    private const float MostSlant = 4f;

    /// <param name="worn">Harm each layer already has.</param>
    public static LayerResult Blow(BodyPartPrototype part, ReadOnlySpan<float> worn, string kind, float damage, float areaMm2,
        ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials)
    {
        var result = new LayerResult(part);
        bool holds = part.Inside.IsValid;
        for (int i = 0; i < part.Layers.Count && damage > 0f; i++)
        {
            var layer = part.Layers[i];
            holds |= layer.Holds.Count > 0;
            if (Material(layer, materials) is { } material && !Slips(layer, areaMm2, ref random))
            {
                float left = Left(layer, worn[i]), whole = Whole(layer, left);
                damage = MathF.Max(0f, damage - material.Resist.GetValueOrDefault(kind) * whole);
                float taken = MathF.Min(MathF.Min(damage, layer.Mm * material.Takes.GetValueOrDefault(kind) * whole), left);
                Hurt(result, i, layer, material, left, taken);
                damage -= taken;
            }
            result.Past[i] = damage;
        }
        if (holds) result.Inside = damage;
        return result;
    }

    public static LayerResult Shot(BodyPartPrototype part, ReadOnlySpan<float> worn, in LayerShot shot, in LayerPath path,
        ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials, PenetrationMmSqFn penetration)
    {
        var result = new LayerResult(part);
        float energy = 0.5f * Mass(shot) * shot.Speed * shot.Speed;
        float size = shot.Ammo.ProjectileDiameterMm, areaMm2 = MathF.PI * 0.25f * size * size;
        int count = part.Layers.Count;

        // In, through the middle, and out again. A layer that the shot only grazes is crossed in two halves.
        float depth = 0f;
        for (int i = 0; i < count; depth += part.Layers[i++].Mm) Cross(result, i, depth, worn, shot, path, areaMm2, ref energy, ref random, materials, penetration);
        if (energy > 0f && part.Inside.IsValid && materials(part.Inside.Id!) is { } inside)
            result.Inside = shot.PerJoule * Lose(inside, 2f * Half(path, depth) * path.Slant, shot, ref energy, penetration);
        Array.Fill(result.Past, result.Inside);
        for (int i = count - 1; i >= 0; i--)
        {
            depth -= part.Layers[i].Mm;
            Cross(result, i, depth, worn, shot, path, areaMm2, ref energy, ref random, materials, penetration);
        }
        result.ExitSpeed = MathF.Sqrt(2f * energy / Mass(shot));
        return result;
    }

    private static void Cross(LayerResult result, int i, float depth, ReadOnlySpan<float> worn, in LayerShot shot, in LayerPath path, float areaMm2,
        ref float energy, ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials, PenetrationMmSqFn penetration)
    {
        var layer = result.Part.Layers[i];
        float mm = (Half(path, depth) - Half(path, depth + layer.Mm)) * path.Slant;
        if (energy <= 0f || mm <= 0f || Material(layer, materials) is not { } material || Slips(layer, areaMm2, ref random)) return;

        float damage = shot.PerJoule * Lose(material, mm, shot, ref energy, penetration);
        float left = Left(layer, worn[i] + result.Harm[i]), whole = Whole(layer, left);
        float crush = Math.Clamp(material.CrushShare, 0f, 1f);
        float taken = Taken(DamagePrototype.Crushing, crush);
        foreach (var (kind, share) in shot.Harm) taken += Taken(kind, share * (1f - crush));
        Hurt(result, i, layer, material, left, MathF.Min(taken, left));

        // Resist counts for each kind by its share of the damage. It doesn't slow the shot: the formula already did.
        float Taken(string kind, float share) => MathF.Max(0f, damage - material.Resist.GetValueOrDefault(kind) * whole) * share;
    }

    /// <summary>Takes the energy that so much of a material costs the shot, and returns it.</summary>
    private static float Lose(LayerMaterialPrototype material, float mm, in LayerShot shot, ref float energy, PenetrationMmSqFn penetration)
    {
        if (mm <= 0f) return 0f;
        float far = MathF.Sqrt(penetration(shot.Ammo, MathF.Sqrt(2f * energy / Mass(shot)), material.StrengthMpa, 0f));
        float lost = far <= 0f ? energy : MathF.Min(energy, energy * mm / far * (material.Soft ? shot.Spread : 1f));
        energy -= lost;
        if (energy < Spent) energy = 0f;
        return lost;
    }

    private static float Mass(in LayerShot shot) => MathF.Max(1e-5f, shot.Ammo.ProjectileMassGrams / 1000f);

    /// <summary>Half the way (mm) through what lies deeper than <paramref name="depth"/>.</summary>
    private static float Half(in LayerPath path, float depth)
    {
        float radius = path.RadiusMm - depth;
        return radius > path.MissMm ? MathF.Sqrt(radius * radius - path.MissMm * path.MissMm) : 0f;
    }

    /// <summary>The way of a shot that enters a hit shape at <paramref name="point"/>.</summary>
    public static LayerPath PathThrough(BodyPartPrototype part, BoneColliderDefinition shape, in ColliderPose pose, Vector3D<double> point, Vector3 direction)
    {
        var inverse = Quaternion.Inverse(pose.Rotation);
        var between = point - pose.Center;
        Vector3 at = Vector3.Transform(new Vector3((float)between.X, (float)between.Y, (float)between.Z), inverse);
        Vector3 along = Vector3.Normalize(Vector3.Transform(direction, inverse));

        float radius, miss, slant = 1f;
        if (shape.Shape == ColliderShapeKind.Box)
        {
            // A corner is no thicker than the way through it.
            Vector3 half = BoneColliderMath.ScaledSize(shape) * 0.5f;
            radius = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
            float way = 0.5f * Through(at, along, half);
            if (part.Inside.IsValid) return new LayerPath(way * 1000f);
            slant = Math.Clamp(way / radius, 1f, MostSlant);
            way = MathF.Min(way, radius);
            miss = MathF.Sqrt(radius * radius - way * way);
        }
        else
        {
            radius = BoneColliderMath.ScaledRadius(shape);
            if (shape.Shape != ColliderShapeKind.Sphere)
            {
                // Across a limb: only the way around its length counts, and a shot along it is in each layer for longer.
                float across = MathF.Sqrt(along.X * along.X + along.Z * along.Z);
                if (across > 1f / MostSlant) slant = 1f / across;
                else slant = MostSlant;
                at.Y = 0f;
                along = across > 1e-4f ? new Vector3(along.X, 0f, along.Z) / across : Vector3.Zero;
            }
            miss = (at - along * Vector3.Dot(at, along)).Length();
        }
        // The layers of a solid part add up to its radius, near enough: the shape is scaled to them.
        float mm = part.Inside.IsValid || radius <= 0f ? 1000f : part.ThicknessMm / radius;
        return new LayerPath(radius * mm, miss * mm, slant);
    }

    /// <summary>How far (m) a line that enters a box goes until it leaves it.</summary>
    private static float Through(Vector3 at, Vector3 along, Vector3 half)
    {
        float far = float.MaxValue;
        for (int i = 0; i < 3; i++)
            if (MathF.Abs(along[i]) > 1e-5f) far = MathF.Min(far, (MathF.CopySign(half[i], along[i]) - at[i]) / along[i]);
        return MathF.Max(0f, far);
    }

    // ------------------------------------------------------------------ one layer

    private static LayerMaterialPrototype? Material(BodyLayer layer, Func<string, LayerMaterialPrototype?> materials) =>
        layer.Material.IsValid ? materials(layer.Material.Id!) : null;

    private static float Left(BodyLayer layer, float worn) => MathF.Max(0f, layer.Integrity - worn);
    private static float Whole(BodyLayer layer, float left) => layer.Integrity > 0f ? left / layer.Integrity : 0f;

    /// <summary>A hit bigger than a gap is always caught. One draw for any other.</summary>
    private static bool Slips(BodyLayer layer, float areaMm2, ref SharedRandom random) =>
        layer.Porosity > 0f && areaMm2 <= layer.GapMm2 && random.Value() < layer.Porosity;

    private static void Hurt(LayerResult result, int i, BodyLayer layer, LayerMaterialPrototype material, float left, float taken)
    {
        result.Harm[i] += taken;
        float breaks = layer.Integrity * material.BreaksBelow;
        if (left >= breaks && left - taken < breaks) result.Broke |= 1u << i;
    }
}
