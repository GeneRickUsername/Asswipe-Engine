using Asswipe.Shared.Prototypes.Body;
using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>Same signature as BallisticPenetrationCalculatorSystem.ComputePenetrationMmSq.</summary>
public delegate float PenetrationMmSqFn(in AmmunitionComponent ammo, float impactVelocityMps, float targetUtsMpa, float obliquityDegrees);

/// <summary>
/// The one damage model players and enemies share. Pure: no ECS access, so the editor, tests and the server can all run it.
///
/// <list type="bullet">
/// <item><b>Ballistic / Arrow</b>: steep hits that do not overmatch the outer layer ricochet. Otherwise each layer in turn is
/// tested with <see cref="PenetrationMmSqFn"/> (BallisticPenetrationCalculatorSystem): a pierced layer costs speed
/// (v *= sqrt(1 - t / pen)), the first layer that holds stops the projectile (partial or stopped).</item>
/// <item><b>Blows</b> (blades, blunt weapons, fists, thrown things): each layer takes off what its material resists and takes
/// of that kind of damage, as the layers of a body do (<see cref="LayerModel"/>). Slope makes a layer thicker for an edge.</item>
/// <item>What a layer stops goes on as crushing through the padding behind it, by the BluntTransfer of what stopped it. Blades
/// bounce off hard plates, and fists on them hurt the attacker.</item>
/// <item>A layer with gaps (mail) can be missed by a hit no bigger than one.</item>
/// </list>
/// Momentum always reaches the body (armor spreads a hit, it does not cancel it), so a stopped round still makes a heavy
/// hit react; only ricochets shed most of it.
/// </summary>
public static class DamageModel
{
    private static readonly float[] ZoneMultipliers = BuildZoneMultipliers();

    private static float[] BuildZoneMultipliers()
    {
        var m = new float[Enum.GetValues<HitZone>().Length];
        Array.Fill(m, 1f);
        m[(int)HitZone.Head] = 2.5f;
        m[(int)HitZone.Neck] = 2.0f;
        m[(int)HitZone.Chest] = 1.2f;
        m[(int)HitZone.Abdomen] = 1.1f;
        m[(int)HitZone.Pelvis] = 1.0f;
        m[(int)HitZone.UpperArm] = 0.6f;
        m[(int)HitZone.LowerArm] = 0.5f;
        m[(int)HitZone.Hand] = 0.35f;
        m[(int)HitZone.UpperLeg] = 0.7f;
        m[(int)HitZone.LowerLeg] = 0.55f;
        m[(int)HitZone.Foot] = 0.35f;
        m[(int)HitZone.Tail] = 0.6f;
        m[(int)HitZone.Appendage] = 0.6f;
        return m;
    }

    public static float ZoneMultiplier(HitZone zone) => (int)zone < ZoneMultipliers.Length ? ZoneMultipliers[(int)zone] : 1f;

    private struct Layer
    {
        public LayerMaterialPrototype Material;
        /// <summary>What is left of it (mm), and as a share.</summary>
        public float Thickness, Integrity;
        public float Angle;
        public int Plate;
        /// <summary>Obliquity of the hit on this layer's plate before its extra slope (degrees).</summary>
        public float Base;
    }

    /// <summary>
    /// Resolves one hit against the plates covering the hit point (outermost first).
    /// <paramref name="surfaceNormal"/> is the outward collider normal at the hit point (world).
    /// <paramref name="layered"/>: the body has layers that decide what a hit does to it (<see cref="LayerModel"/>), so the zone doesn't.
    /// <paramref name="kind"/>: the kind of damage it does until something stops it.
    /// </summary>
    public static DamageResult Resolve(in DamageInput input, DamagePrototype kind, Vector3 surfaceNormal, IReadOnlyList<ArmorStackEntry> stack, HitZone zone,
        Func<string, LayerMaterialPrototype?> materials, PenetrationMmSqFn penetration, ref SharedRandom random, bool layered = false)
    {
        var result = ResolveArmor(input, kind, surfaceNormal, stack, layered ? 1f : ZoneMultiplier(zone), materials, penetration, ref random);
        result.Wound = WoundRules.Of(input.Type, input.Sharpness, result.Outcome);
        return result;
    }

    private static DamageResult ResolveArmor(in DamageInput input, DamagePrototype kind, Vector3 surfaceNormal, IReadOnlyList<ArmorStackEntry> stack, float zoneMul,
        Func<string, LayerMaterialPrototype?> materials, PenetrationMmSqFn penetration, ref SharedRandom random)
    {
        Vector3 dir = input.Direction.LengthSquared() > 1e-10f ? Vector3.Normalize(input.Direction) : -Vector3.UnitZ;
        Vector3 n = surfaceNormal.LengthSquared() > 1e-10f ? Vector3.Normalize(surfaceNormal) : -dir;
        float baseObliquity = ObliquityOf(dir, n);

        float size = input.Ammo.ProjectileDiameterMm;
        float areaMm2 = input.HasAmmo ? MathF.PI * 0.25f * size * size : kind.AreaMm2;
        var layers = new List<Layer>();
        for (int p = 0; p < stack.Count; p++)
        {
            float integrity = Math.Clamp(stack[p].Integrity, 0f, 1f);
            float plateBase = stack[p].Normal.LengthSquared() > 1e-10f ? ObliquityOf(dir, Vector3.Normalize(stack[p].Normal)) : baseObliquity;
            foreach (var l in stack[p].Plate.Layers)
            {
                var mat = l.Material.IsValid ? materials(l.Material.Id!) : null;
                float t = l.ThicknessMm * integrity;
                if (mat == null || t < 0.01f || LayerModel.Slips(l.Porosity, l.GapMm2, areaMm2, ref random)) continue;
                layers.Add(new Layer { Material = mat, Thickness = t, Integrity = integrity, Angle = stack[p].Plate.AngleDegrees, Plate = p, Base = plateBase });
            }
        }

        var result = new DamageResult
        {
            PlatesHit = stack.Count,
            PlateWear = new float[stack.Count],
            ObliquityDegrees = MathF.Min(89f, (stack.Count > 0 && stack[0].Normal.LengthSquared() > 1e-10f ? ObliquityOf(dir, Vector3.Normalize(stack[0].Normal)) : baseObliquity)
                                              + (stack.Count > 0 ? stack[0].Plate.AngleDegrees : 0f)),
            ResidualVelocityMps = input.VelocityMps,
            Impulse = input.Momentum * ImpulseShare(input.Type),
            Deflected = dir
        };

        if (layers.Count == 0)
        {
            result.Outcome = PenetrationOutcome.Unarmored;
            result.BodyDamage = input.BaseDamage * zoneMul;
            return result;
        }

        switch (input.Type)
        {
            case DamageType.Ballistic:
            case DamageType.Arrow:
                // A ricochet leaves along the outer plate's own face.
                Vector3 outerN = stack[layers[0].Plate].Normal.LengthSquared() > 1e-10f ? Vector3.Normalize(stack[layers[0].Plate].Normal) : n;
                ResolveProjectile(input, dir, outerN, baseObliquity, layers, zoneMul, input.Shot.Harm != null ? input.Shot.Crushes : kind.Crushes, penetration, ref result);
                break;
            default:
                ResolveBlow(input, kind, baseObliquity, layers, zoneMul, ref result);
                if (input.Type == DamageType.Throwable) result.Impulse = input.Momentum;
                break;
        }
        return result;
    }

    private static float ImpulseShare(DamageType type) => type == DamageType.Blade ? 0.6f : 1f;

    /// <summary>Angle (degrees) between the shot and a surface's inward normal: 0 = square on, 90 = grazing.</summary>
    public static float ObliquityOf(Vector3 dir, Vector3 outwardNormal) => MathF.Acos(Math.Clamp(Vector3.Dot(-dir, outwardNormal), 0f, 1f)) * (180f / MathF.PI);

    /// <summary>The layer's obliquity: its own plate's (spaced panels each have their own slope) plus the plate's extra slope.</summary>
    private static float Obliquity(float baseObliquity, in Layer l, float max) => MathF.Min(max, l.Base + l.Angle);

    /// <summary>Fraction of blunt energy that gets through layers [from..end).</summary>
    private static float BluntTransfer(List<Layer> layers, int from)
    {
        float transfer = 1f;
        for (int i = Math.Max(0, from); i < layers.Count; i++)
            transfer *= LayerModel.Transfer(layers[i].Material, layers[i].Thickness);
        return transfer;
    }

    private static void ResolveProjectile(in DamageInput input, Vector3 dir, Vector3 n, float baseObliquity, List<Layer> layers, float zoneMul,
        float crushes, PenetrationMmSqFn penetration, ref DamageResult result)
    {
        var ammo = input.HasAmmo ? input.Ammo : new AmmunitionComponent
        {
            ProjectileMassGrams = input.MassKg * 1000f,
            ProjectileDiameterMm = input.Type == DamageType.Arrow ? 9f : 8f,
            PenetrationModel = input.Type == DamageType.Arrow ? PenetrationModelKind.Broadhead : PenetrationModelKind.GillinghamShearPlug,
            PenetrationFactor = input.Type == DamageType.Arrow ? 0.3f : 0.12f
        };
        float v0 = MathF.Max(0.01f, input.VelocityMps), v = v0;

        // Ricochet: steep enough for the outer material, and the round does not overmatch it.
        var outer = layers[0];
        float outerObliquity = Obliquity(baseObliquity, outer, 89f);
        if (Skips(input.Type, ammo, v, outerObliquity, outer.Material, outer.Thickness, penetration))
        {
            Ricochet(input, dir, n, outerObliquity, ref result);
            result.BodyDamage = input.BaseDamage * zoneMul * RicochetShare * BluntTransfer(layers, 0);
            result.PlateWear[outer.Plate] += outer.Material.WearRate * 0.1f;
            return;
        }

        int stoppedAt = -1;
        float depthFraction = 0f;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            float penSq = penetration(ammo, v, l.Material.StrengthMpa, Obliquity(baseObliquity, l, 85f));
            float tSq = l.Thickness * l.Thickness;
            if (penSq >= tSq)
            {
                float pen = MathF.Sqrt(penSq);
                v *= MathF.Sqrt(MathF.Max(0f, 1f - l.Thickness / pen));
                result.LayersPierced++;
                result.PlateWear[l.Plate] += l.Material.WearRate * 0.5f;
            }
            else
            {
                stoppedAt = i;
                depthFraction = MathF.Sqrt(penSq) / l.Thickness;
                result.PlateWear[l.Plate] += l.Material.WearRate * depthFraction;
                break;
            }
        }

        if (stoppedAt < 0)
        {
            result.Outcome = PenetrationOutcome.Full;
            result.ResidualVelocityMps = v;
            result.BodyDamage = input.BaseDamage * zoneMul * Math.Clamp(v / v0, 0.15f, 1f);
            return;
        }

        // What it had left when it was stopped is a blow on what is behind.
        result.ResidualVelocityMps = 0f;
        result.Outcome = result.LayersPierced > 0 || depthFraction > 0.5f ? PenetrationOutcome.Partial : PenetrationOutcome.Stopped;
        var hard = layers[stoppedAt];
        float crushing = input.BaseDamage * (v / v0) * (v / v0) * crushes * LayerModel.Transfer(hard.Material, hard.Thickness);
        result.BodyDamage = zoneMul * Crush(layers, stoppedAt + 1, crushing);
    }

    /// <summary>Damage of a shot that skips off, before what the armor keeps.</summary>
    private const float RicochetShare = 0.04f;

    /// <summary>Whether a shot skips off a layer: it is steep enough for the material, and does not overmatch it.</summary>
    public static bool Skips(DamageType type, in AmmunitionComponent ammo, float speed, float obliquity, LayerMaterialPrototype material, float mm, PenetrationMmSqFn penetration)
    {
        if (material.RicochetAngleDegrees >= 90f || obliquity < material.RicochetAngleDegrees - (type == DamageType.Arrow ? 12f : 0f)) return false;
        float overmatch = 3f * mm;
        return penetration(ammo, speed, material.StrengthMpa, 0f) < overmatch * overmatch;
    }

    /// <summary>A shot skips off a face with this outward normal. What it does to the body is a light knock.</summary>
    public static void Ricochet(in DamageInput input, Vector3 dir, Vector3 n, float obliquity, ref DamageResult result)
    {
        Vector3 normalPart = Vector3.Dot(dir, n) * n;
        Vector3 leave = dir - normalPart * 1.3f;
        result.Outcome = PenetrationOutcome.Ricochet;
        result.Deflected = leave.LengthSquared() > 1e-8f ? Vector3.Normalize(leave) : -dir;
        result.ResidualVelocityMps = input.VelocityMps * 0.6f;
        result.Impulse = input.Momentum * MathF.Cos(obliquity * MathF.PI / 180f) * 1.3f;
        result.BodyDamage = input.BaseDamage * RicochetShare;
    }

    private static void ResolveBlow(in DamageInput input, DamagePrototype kind, float baseObliquity, List<Layer> layers, float zoneMul, ref DamageResult result)
    {
        result.ResidualVelocityMps = 0f;
        var outer = layers[0];
        if (kind.ID == DamagePrototype.Crushing)
        {
            result.Outcome = PenetrationOutcome.Stopped;
            result.BodyDamage = zoneMul * Crush(layers, 0, input.BaseDamage);
            result.Recoil = Math.Clamp(outer.Material.Hardness * (input.Type == DamageType.Unarmed ? 0.8f : 0.2f), 0f, 1f);
            result.PlateWear[outer.Plate] += outer.Material.WearRate * 0.2f * MathF.Min(2f, input.KineticEnergy / 500f);
            return;
        }

        float damage = input.BaseDamage;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            float cos = MathF.Max(0.25f, MathF.Cos(Obliquity(baseObliquity, l, 80f) * MathF.PI / 180f));
            float stops = (LayerModel.Resists(l.Material, kind.ID, l.Integrity) + LayerModel.Takes(l.Material, kind.ID, l.Thickness, 1f)) / cos;
            if (damage > stops)
            {
                damage -= stops;
                result.LayersPierced++;
                result.PlateWear[l.Plate] += l.Material.WearRate * 0.6f;
                continue;
            }
            float depth = damage / MathF.Max(1e-3f, stops);
            result.PlateWear[l.Plate] += l.Material.WearRate * 0.5f * depth;
            result.Recoil = Math.Clamp(l.Material.Hardness * (1f - depth), 0f, 1f);
            result.Outcome = result.LayersPierced > 0 || depth > 0.5f ? PenetrationOutcome.Partial : PenetrationOutcome.Stopped;
            result.BodyDamage = zoneMul * Crush(layers, i + 1, damage * kind.Crushes * LayerModel.Transfer(l.Material, l.Thickness));
            return;
        }
        result.Outcome = PenetrationOutcome.Full;
        result.BodyDamage = damage * zoneMul;
    }

    /// <summary>What is left of a crushing blow behind the layers from <paramref name="from"/> in.</summary>
    private static float Crush(List<Layer> layers, int from, float damage)
    {
        for (int i = from; i < layers.Count && damage > 0f; i++)
            damage -= LayerModel.Resists(layers[i].Material, DamagePrototype.Crushing, layers[i].Integrity)
                      + LayerModel.Takes(layers[i].Material, DamagePrototype.Crushing, layers[i].Thickness, 1f);
        return MathF.Max(0f, damage);
    }

    /// <summary>
    /// Plates of <paramref name="profile"/> covering a hit on <paramref name="bone"/> (zone <paramref name="zone"/>) whose
    /// outward normal in the bone's frame is <paramref name="localNormal"/>, outermost first.
    /// </summary>
    public static void CollectStack(ArmorProfilePrototype? profile, float[]? integrity, string bone, HitZone zone, Vector3 localNormal, List<ArmorStackEntry> stack)
    {
        stack.Clear();
        if (profile == null) return;
        for (int i = 0; i < profile.Plates.Count; i++)
        {
            var plate = profile.Plates[i];
            if (!plate.Covers(bone, zone) || !plate.CoversNormal(localNormal)) continue;
            float health = integrity != null && i < integrity.Length ? integrity[i] : 1f;
            if (health <= 0f) continue;
            stack.Add(new ArmorStackEntry(plate, health));
        }
        stack.Sort((a, b) => b.Plate.Order.CompareTo(a.Plate.Order));
    }
}

