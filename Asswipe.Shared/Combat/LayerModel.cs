using System.Numerics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Combat;

/// <summary>
/// A hit's way through the layers of a body part, from the skin in. Pure, like <see cref="DamageModel"/>, which takes it
/// through the armor in front by the same rules.
/// <list type="bullet">
/// <item>A blow: each layer takes off its flat resist, takes some of the rest as harm, and passes on what remains.</item>
/// <item>A shot: the bullet formula says how much energy each layer costs it, and that energy is the harm. It goes through
/// the middle and out through the same layers, if it gets that far.</item>
/// <item>What a hard layer stops goes on as crushing, less for a thicker layer.</item>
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
    /// <param name="side">The side of the part it lands on, in the bone's frame. Zero: any.</param>
    public static LayerResult Blow(BodyPartPrototype part, ReadOnlySpan<float> worn, DamagePrototype kind, float damage,
        ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials, Vector3 side = default)
    {
        var result = new LayerResult(part);
        Press(result, 0, worn, kind.ID, damage, kind.AreaMm2, kind.Crushes, side, ref random, materials);
        result.Severed = kind.Severs && part.ComesOff && !result.Held && CutThrough(result, worn, materials);
        return result;
    }

    /// <summary>A blow on the layers from <paramref name="from"/> in.</summary>
    private static void Press(LayerResult result, int from, ReadOnlySpan<float> worn, string kind, float damage, float areaMm2, float crushes, Vector3 side,
        ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials)
    {
        var part = result.Part;
        bool holds = part.Inside.IsValid;
        for (int i = 0; i < part.Layers.Count; i++)
        {
            var layer = part.Layers[i];
            holds |= layer.Holds.Count > 0;
            if (i < from || damage <= 0f) continue;
            if (layer.Covers(side) && Material(layer, materials) is { } material && !Slips(layer.Porosity, layer.GapMm2, areaMm2, ref random))
            {
                float met = damage, left = Left(layer, worn[i] + result.Harm[i]), whole = Whole(layer, left);
                damage = MathF.Max(0f, damage - Resists(material, kind, whole));
                float taken = MathF.Min(MathF.Min(damage, Takes(material, kind, layer.Mm, whole)), left);
                Hurt(result, i, layer, material, left, taken);
                damage -= taken;
                if (damage <= 0f && material.Hard && kind != DamagePrototype.Crushing)
                    (damage, kind, areaMm2, result.Held) = (met * crushes * Transfer(material, layer.Mm), DamagePrototype.Crushing, float.MaxValue, true);
            }
            result.Past[i] = damage;
        }
        if (holds) result.Inside += damage;
    }

    /// <summary>Every layer is open, and hardly anything is left of the innermost, which this blow reached.</summary>
    private static bool CutThrough(LayerResult result, ReadOnlySpan<float> worn, Func<string, LayerMaterialPrototype?> materials)
    {
        int last = result.Harm.Length - 1;
        if (last < 0 || result.Harm[last] <= 0f) return false;
        for (int i = 0; i < last; i++) if (worn[i] + result.Harm[i] <= 0f) return false;
        var layer = result.Part.Layers[last];
        return Material(layer, materials) is { PartsBelow: > 0f } material && Left(layer, worn[last] + result.Harm[last]) < layer.Integrity * material.PartsBelow;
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
        for (int i = 0; i < count; depth += part.Layers[i++].Mm)
        {
            float lost = Cross(result, i, depth, worn, shot, path, path.In, areaMm2, ref energy, ref random, materials, penetration);
            if (energy > 0f || lost <= 0f || Material(part.Layers[i], materials) is not { Hard: true } hard) continue;
            // It stopped in something hard, which passes on the blow.
            result.Held = true;
            result.Past[i] = lost * shot.Crushes * Transfer(hard, part.Layers[i].Mm);
            Press(result, i + 1, worn, DamagePrototype.Crushing, result.Past[i], float.MaxValue, 0f, path.In, ref random, materials);
            return result;
        }
        if (energy > 0f && part.Inside.IsValid && materials(part.Inside.Id!) is { } inside)
            result.Inside = shot.PerJoule * Lose(inside, 2f * Half(path, depth) * path.Slant, shot, ref energy, penetration);
        Array.Fill(result.Past, result.Inside);
        for (int i = count - 1; i >= 0; i--)
        {
            depth -= part.Layers[i].Mm;
            Cross(result, i, depth, worn, shot, path, path.Out, areaMm2, ref energy, ref random, materials, penetration);
        }
        result.ExitSpeed = MathF.Sqrt(2f * energy / Mass(shot));
        return result;
    }

    /// <summary>Returns the damage in what the layer cost it.</summary>
    private static float Cross(LayerResult result, int i, float depth, ReadOnlySpan<float> worn, in LayerShot shot, in LayerPath path, Vector3 side, float areaMm2,
        ref float energy, ref SharedRandom random, Func<string, LayerMaterialPrototype?> materials, PenetrationMmSqFn penetration)
    {
        var layer = result.Part.Layers[i];
        float mm = (Half(path, depth) - Half(path, depth + layer.Mm)) * path.Slant;
        if (energy <= 0f || mm <= 0f || !layer.Covers(side) || Material(layer, materials) is not { } material || Slips(layer.Porosity, layer.GapMm2, areaMm2, ref random)) return 0f;

        float damage = shot.PerJoule * Lose(material, mm, shot, ref energy, penetration);
        float left = Left(layer, worn[i] + result.Harm[i]), whole = Whole(layer, left);
        float crush = Math.Clamp(material.CrushShare, 0f, 1f);
        float taken = Taken(DamagePrototype.Crushing, crush);
        foreach (var (kind, share) in shot.Harm) taken += Taken(kind, share * (1f - crush));
        Hurt(result, i, layer, material, left, MathF.Min(taken, left));
        return damage;

        // Resist counts for each kind by its share of the damage. It doesn't slow the shot: the formula already did.
        float Taken(string kind, float share) => MathF.Max(0f, damage - Resists(material, kind, whole)) * share;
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
    public static LayerPath PathThrough(BodyPartPrototype part, BoneColliderDefinition shape, in ColliderPose pose, Vector3D<double> point, Vector3 direction, Vector3 normal = default)
    {
        var inverse = Quaternion.Inverse(pose.Rotation);
        var between = point - pose.Center;
        Vector3 at = Vector3.Transform(new Vector3((float)between.X, (float)between.Y, (float)between.Z), inverse);
        Vector3 along = Vector3.Normalize(Vector3.Transform(direction, inverse)), leaves = Vector3.Transform(along, shape.Rotation);

        Vector3 side = Vector3.Transform(Vector3.Transform(normal, inverse), shape.Rotation);
        float radius, miss, slant = 1f;
        if (shape.Shape == ColliderShapeKind.Box)
        {
            // A corner is no thicker than the way through it.
            Vector3 half = BoneColliderMath.ScaledSize(shape) * 0.5f;
            radius = MathF.Min(half.X, MathF.Min(half.Y, half.Z));
            float way = 0.5f * Through(at, along, half);
            if (part.Inside.IsValid) return new LayerPath(way * 1000f, 0f, 1f, side, leaves);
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
        return new LayerPath(radius * mm, miss * mm, slant, side, leaves);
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
    internal static bool Slips(float porosity, float gapMm2, float areaMm2, ref SharedRandom random) =>
        porosity > 0f && areaMm2 <= gapMm2 && random.Value() < porosity;

    /// <summary>The flat damage a layer takes off, and the most it takes after that.</summary>
    internal static float Resists(LayerMaterialPrototype material, string kind, float whole) => material.Resist.GetValueOrDefault(kind) * whole;
    internal static float Takes(LayerMaterialPrototype material, string kind, float mm, float whole) => mm * material.Takes.GetValueOrDefault(kind) * whole;

    /// <summary>Share of a hit it stops that comes out behind it.</summary>
    internal static float Transfer(LayerMaterialPrototype material, float mm) => MathF.Pow(Math.Clamp(material.BluntTransfer, 0f, 1f), mm / 10f);

    private static void Hurt(LayerResult result, int i, BodyLayer layer, LayerMaterialPrototype material, float left, float taken)
    {
        result.Harm[i] += taken;
        if (material.Numb) result.Numb += taken;
        float breaks = layer.Integrity * material.BreaksBelow;
        if (left >= breaks && left - taken < breaks) result.Broke |= 1u << i;
    }
}
