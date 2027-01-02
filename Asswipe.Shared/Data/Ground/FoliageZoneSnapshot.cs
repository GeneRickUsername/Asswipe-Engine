using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// Immutable, background-thread-safe snapshot of all <see cref="FoliageZoneComponent"/> entities and automatic
/// <c>LevelStamp</c> clearings transformed into one planet's local coordinate frame.
/// </summary>
public sealed class FoliageZoneSnapshot
{
    public static readonly FoliageZoneSnapshot Empty = new(Array.Empty<ZoneEntry>(), 0);

    public readonly struct ZoneEntry
    {
        public readonly FoliageZoneShape Shape;
        public readonly Vector3D<double> LocalCenter;
        public readonly Quaternion InverseLocalRotation;
        public readonly float Radius;
        public readonly Vector3 HalfExtents;
        public readonly float Falloff;
        public readonly float BoundingRadius;
        public readonly int Priority;
        public readonly float DensityMultiplier;
        public readonly float ScaleMultiplier;
        public readonly string[]? PromoteSpecies;
        public readonly float PromotedDensityPerHectare;
        public readonly string[]? ExcludeSpecies;
        public readonly int SeedOffset;
        public readonly Vector4 TintOverride;

        public ZoneEntry(
            FoliageZoneShape shape,
            Vector3D<double> localCenter,
            Quaternion localRotation,
            float radius,
            Vector3 halfExtents,
            float falloff,
            int priority,
            float densityMultiplier,
            float scaleMultiplier,
            string[]? promoteSpecies,
            float promotedDensityPerHectare,
            string[]? excludeSpecies,
            int seedOffset,
            Vector4 tintOverride)
        {
            Shape = shape;
            LocalCenter = localCenter;
            InverseLocalRotation = Quaternion.Inverse(Quaternion.Normalize(localRotation.LengthSquared() > 1e-6f ? localRotation : Quaternion.Identity));
            Radius = MathF.Max(0f, radius);
            HalfExtents = Vector3.Max(halfExtents, Vector3.Zero);
            Falloff = MathF.Max(0f, falloff);
            BoundingRadius = shape switch
            {
                FoliageZoneShape.Sphere => Radius + Falloff,
                FoliageZoneShape.Cylinder => MathF.Sqrt(Radius * Radius + HalfExtents.Y * HalfExtents.Y) + Falloff,
                _ => HalfExtents.Length() + Falloff
            };
            Priority = priority;
            DensityMultiplier = MathF.Max(0f, densityMultiplier);
            ScaleMultiplier = Math.Clamp(scaleMultiplier <= 0f ? 1f : scaleMultiplier, 0.1f, 5f);
            PromoteSpecies = promoteSpecies;
            PromotedDensityPerHectare = MathF.Max(0f, promotedDensityPerHectare);
            ExcludeSpecies = excludeSpecies;
            SeedOffset = seedOffset;
            TintOverride = tintOverride;
        }

        /// <summary>Returns influence weight in [0..1] (1 inside core, smooth Hermite fade over Falloff, 0 outside).</summary>
        public float WeightAt(in Vector3D<double> planetLocalPos)
        {
            double dx = planetLocalPos.X - LocalCenter.X;
            double dy = planetLocalPos.Y - LocalCenter.Y;
            double dz = planetLocalPos.Z - LocalCenter.Z;
            double distSq = dx * dx + dy * dy + dz * dz;
            if (distSq >= (double)BoundingRadius * BoundingRadius) return 0f;

            float signedDist;
            if (Shape == FoliageZoneShape.Sphere)
            {
                signedDist = (float)Math.Sqrt(distSq) - Radius;
            }
            else
            {
                var rel = Vector3.Transform(new Vector3((float)dx, (float)dy, (float)dz), InverseLocalRotation);
                if (Shape == FoliageZoneShape.Cylinder)
                {
                    float radial = MathF.Sqrt(rel.X * rel.X + rel.Z * rel.Z) - Radius;
                    float vertical = MathF.Abs(rel.Y) - HalfExtents.Y;
                    float outside = MathF.Sqrt(MathF.Max(radial, 0f) * MathF.Max(radial, 0f) + MathF.Max(vertical, 0f) * MathF.Max(vertical, 0f));
                    signedDist = outside + MathF.Min(MathF.Max(radial, vertical), 0f);
                }
                else
                {
                    var q = Vector3.Abs(rel) - HalfExtents;
                    var qPos = Vector3.Max(q, Vector3.Zero);
                    signedDist = qPos.Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0f);
                }
            }

            if (signedDist <= 0f) return 1f;
            if (Falloff <= 1e-4f || signedDist >= Falloff) return 0f;
            float t = 1f - signedDist / Falloff;
            return t * t * (3f - 2f * t);
        }

        public bool Excludes(string speciesId)
        {
            if (ExcludeSpecies == null || ExcludeSpecies.Length == 0) return false;
            for (int i = 0; i < ExcludeSpecies.Length; i++)
                if (string.Equals(ExcludeSpecies[i], speciesId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public bool Promotes(string speciesId)
        {
            if (PromoteSpecies == null || PromoteSpecies.Length == 0) return false;
            for (int i = 0; i < PromoteSpecies.Length; i++)
                if (string.Equals(PromoteSpecies[i], speciesId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }

    public readonly struct ZoneEvaluation
    {
        public readonly float DensityMultiplier;
        public readonly float ScaleMultiplier;
        public readonly float PromotedDensityPerHectare;
        public readonly int SeedOffset;
        public readonly Vector4 TintOverride;

        public ZoneEvaluation(float densityMultiplier, float scaleMultiplier, float promotedDensityPerHectare, int seedOffset, Vector4 tintOverride)
        {
            DensityMultiplier = densityMultiplier;
            ScaleMultiplier = scaleMultiplier;
            PromotedDensityPerHectare = promotedDensityPerHectare;
            SeedOffset = seedOffset;
            TintOverride = tintOverride;
        }

        public static readonly ZoneEvaluation Neutral = new(1f, 1f, 0f, 0, Vector4.Zero);
    }

    private readonly ZoneEntry[] _zones; // sorted ascending by Priority so higher priority wins cleanly

    public int Fingerprint { get; }
    public int Count => _zones.Length;
    public ReadOnlySpan<ZoneEntry> Entries => _zones;

    public FoliageZoneSnapshot(ZoneEntry[] zones, int fingerprint)
    {
        if (zones.Length > 1)
            Array.Sort(zones, static (a, b) => a.Priority.CompareTo(b.Priority));
        _zones = zones;
        Fingerprint = fingerprint;
    }

    /// <summary>Fast coarse check: returns true if any zone overlaps a cell bounding sphere.</summary>
    public bool AnyOverlapsSphere(in Vector3D<double> cellCenter, double cellRadius)
    {
        for (int i = 0; i < _zones.Length; i++)
        {
            ref readonly var z = ref _zones[i];
            double r = cellRadius + z.BoundingRadius;
            if ((cellCenter - z.LocalCenter).LengthSquared < r * r) return true;
        }
        return false;
    }

    /// <summary>Collects any extra species promoted by zones overlapping this cell sphere.</summary>
    public void CollectPromotedSpecies(in Vector3D<double> cellCenter, double cellRadius, HashSet<string> into)
    {
        for (int i = 0; i < _zones.Length; i++)
        {
            ref readonly var z = ref _zones[i];
            if (z.PromoteSpecies == null || z.PromoteSpecies.Length == 0) continue;
            double r = cellRadius + z.BoundingRadius;
            if ((cellCenter - z.LocalCenter).LengthSquared >= r * r) continue;
            for (int k = 0; k < z.PromoteSpecies.Length; k++)
                into.Add(z.PromoteSpecies[k]);
        }
    }

    /// <summary>
    /// Evaluates all overlapping zones at <paramref name="planetLocalPos"/> for <paramref name="speciesId"/>.
    /// Zones are applied in ascending priority order so higher-priority clearings/groves override lower-priority ones.
    /// </summary>
    public ZoneEvaluation Evaluate(in Vector3D<double> planetLocalPos, string speciesId)
    {
        if (_zones.Length == 0) return ZoneEvaluation.Neutral;

        float density = 1f;
        float scale = 1f;
        float promoted = 0f;
        int seedOffset = 0;
        Vector4 tint = Vector4.Zero;

        for (int i = 0; i < _zones.Length; i++)
        {
            ref readonly var z = ref _zones[i];
            float w = z.WeightAt(planetLocalPos);
            if (w <= 0f) continue;

            if (z.Excludes(speciesId))
            {
                density *= (1f - w);
                promoted *= (1f - w);
                continue;
            }

            bool hasSpecificExclude = z.ExcludeSpecies is { Length: > 0 };
            bool promotesThis = z.Promotes(speciesId);
            bool hasSpecificPromote = z.PromoteSpecies is { Length: > 0 };

            // A zone with ExcludeSpecies only filters those species unless DensityMultiplier != 1.
            // A zone with PromoteSpecies boosts/injects those species without wiping out unrelated species unless DensityMultiplier < 1.
            if (promotesThis)
            {
                float targetDensity = MathF.Max(z.DensityMultiplier, 1f);
                density = density + (targetDensity - density) * w;
                promoted = MathF.Max(promoted, z.PromotedDensityPerHectare * w);
                scale = scale + (z.ScaleMultiplier - scale) * w;
                if (w > 0.5f && z.SeedOffset != 0) seedOffset = z.SeedOffset;
                if (z.TintOverride.W > 0f)
                {
                    float tw = z.TintOverride.W * w;
                    tint = new Vector4(
                        tint.W > 0f ? Vector3.Lerp(new Vector3(tint.X, tint.Y, tint.Z), new Vector3(z.TintOverride.X, z.TintOverride.Y, z.TintOverride.Z), tw)
                                    : new Vector3(z.TintOverride.X, z.TintOverride.Y, z.TintOverride.Z),
                        MathF.Min(1f, tint.W + tw));
                }
            }
            else if (!hasSpecificPromote && !hasSpecificExclude)
            {
                // General zone (clearing or global density/scale modifier)
                density = density + (z.DensityMultiplier - density) * w;
                promoted *= MathF.Min(1f, 1f - w + z.DensityMultiplier * w);
                scale = scale + (z.ScaleMultiplier - scale) * w;
                if (w > 0.5f && z.SeedOffset != 0) seedOffset = z.SeedOffset;
                if (z.TintOverride.W > 0f)
                {
                    float tw = z.TintOverride.W * w;
                    tint = new Vector4(
                        tint.W > 0f ? Vector3.Lerp(new Vector3(tint.X, tint.Y, tint.Z), new Vector3(z.TintOverride.X, z.TintOverride.Y, z.TintOverride.Z), tw)
                                    : new Vector3(z.TintOverride.X, z.TintOverride.Y, z.TintOverride.Z),
                        MathF.Min(1f, tint.W + tw));
                }
            }
            else if (z.DensityMultiplier < 0.999f)
            {
                // Zone also suppresses non-promoted species (e.g. replace everything with palms)
                density = density + (z.DensityMultiplier - density) * w;
            }
        }

        return new ZoneEvaluation(MathF.Max(0f, density), scale, promoted, seedOffset, tint);
    }
}
