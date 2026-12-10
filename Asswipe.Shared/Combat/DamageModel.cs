using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>Same signature as BallisticPenetrationCalculatorSystem.ComputePenetrationMmSq.</summary>
public delegate float PenetrationMmSqFn(in AmmunitionComponent ammo, float impactVelocityMps, float targetUtsMpa, float obliquityDegrees);

/// <summary>
/// One plate in the stack covering a hit point, with its current integrity (1 = new, 0 = destroyed). <paramref name="Normal"/>
/// is the plate's own outward surface normal where the hit crosses it (world), for plates with real geometry (armor
/// piece panels); zero means the plate lies on the hit surface (profile plates, shields).
/// </summary>
public readonly record struct ArmorStackEntry(ArmorPlateDefinition Plate, float Integrity, System.Numerics.Vector3 Normal = default);

/// <summary>
/// The one damage model players and enemies share. Pure: no ECS access, so the editor, tests and the server can all run it.
///
/// <list type="bullet">
/// <item><b>Ballistic / Arrow</b>: steep hits that do not overmatch the outer layer ricochet. Otherwise each layer in turn is
/// tested with <see cref="PenetrationMmSqFn"/> (BallisticPenetrationCalculatorSystem): a pierced layer costs speed
/// (v *= sqrt(1 - t / pen)), the first layer that holds stops the projectile (partial or stopped).</item>
/// <item><b>Blade</b> (and sharp throwables): cutting energy (KE scaled by sharpness) is spent per layer as
/// CutResistance x thickness / cos(obliquity). A blade that fails to cut becomes blunt trauma and recoils off hard plates.</item>
/// <item><b>Blunt / Unarmed</b> (and blunt throwables): nothing penetrates; damage passes through by each layer's
/// BluntTransfer^(thickness / 10 mm). Fists on hard armor recoil into the attacker.</item>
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
        public ArmorMaterialPrototype Material;
        public float Thickness;
        public float Angle;
        public int Plate;
        /// <summary>Obliquity of the hit on this layer's plate before its extra slope (degrees).</summary>
        public float Base;
    }

    /// <summary>
    /// Resolves one hit against the plates covering the hit point (outermost first).
    /// <paramref name="surfaceNormal"/> is the outward collider normal at the hit point (world).
    /// </summary>
    public static DamageResult Resolve(in DamageInput input, Vector3 surfaceNormal, IReadOnlyList<ArmorStackEntry> stack, HitZone zone,
        Func<string, ArmorMaterialPrototype?> materials, PenetrationMmSqFn penetration)
    {
        var result = ResolveArmor(input, surfaceNormal, stack, zone, materials, penetration);
        result.Wound = WoundRules.Of(input.Type, input.Sharpness, result.Outcome, input.Wound);
        return result;
    }

    private static DamageResult ResolveArmor(in DamageInput input, Vector3 surfaceNormal, IReadOnlyList<ArmorStackEntry> stack, HitZone zone,
        Func<string, ArmorMaterialPrototype?> materials, PenetrationMmSqFn penetration)
    {
        Vector3 dir = input.Direction.LengthSquared() > 1e-10f ? Vector3.Normalize(input.Direction) : -Vector3.UnitZ;
        Vector3 n = surfaceNormal.LengthSquared() > 1e-10f ? Vector3.Normalize(surfaceNormal) : -dir;
        float baseObliquity = ObliquityOf(dir, n);
        float zoneMul = ZoneMultiplier(zone);

        var layers = new List<Layer>();
        for (int p = 0; p < stack.Count; p++)
        {
            float integrity = Math.Clamp(stack[p].Integrity, 0f, 1f);
            float plateBase = stack[p].Normal.LengthSquared() > 1e-10f ? ObliquityOf(dir, Vector3.Normalize(stack[p].Normal)) : baseObliquity;
            foreach (var l in stack[p].Plate.Layers)
            {
                var mat = l.Material.IsValid ? materials(l.Material.Id!) : null;
                float t = l.ThicknessMm * integrity;
                if (mat == null || t < 0.01f) continue;
                layers.Add(new Layer { Material = mat, Thickness = t, Angle = stack[p].Plate.AngleDegrees, Plate = p, Base = plateBase });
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
                ResolveProjectile(input, dir, outerN, baseObliquity, layers, zoneMul, penetration, ref result);
                break;
            case DamageType.Blade:
                ResolveBlade(input, baseObliquity, layers, zoneMul, ref result);
                break;
            case DamageType.Throwable when input.Sharpness >= 0.5f:
                ResolveBlade(input, baseObliquity, layers, zoneMul, ref result);
                result.Impulse = input.Momentum;
                break;
            default:
                ResolveBlunt(input, layers, zoneMul, ref result);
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
            transfer *= MathF.Pow(Math.Clamp(layers[i].Material.BluntTransfer, 0f, 1f), layers[i].Thickness / 10f);
        return transfer;
    }

    private static void ResolveProjectile(in DamageInput input, Vector3 dir, Vector3 n, float baseObliquity, List<Layer> layers, float zoneMul,
        PenetrationMmSqFn penetration, ref DamageResult result)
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
        float critical = outer.Material.RicochetAngleDegrees - (input.Type == DamageType.Arrow ? 12f : 0f);
        if (outerObliquity >= critical)
        {
            float squarePenSq = penetration(ammo, v, outer.Material.UtsMpa, 0f);
            float overmatch = 3f * outer.Thickness;
            if (squarePenSq < overmatch * overmatch)
            {
                Vector3 normalPart = Vector3.Dot(dir, n) * n;
                Vector3 tangent = dir - normalPart;
                Vector3 leave = tangent - normalPart * 0.3f;
                float cos = MathF.Cos(outerObliquity * MathF.PI / 180f);
                result.Outcome = PenetrationOutcome.Ricochet;
                result.Deflected = leave.LengthSquared() > 1e-8f ? Vector3.Normalize(leave) : -dir;
                result.ResidualVelocityMps = v * 0.6f;
                result.Impulse = input.Momentum * cos * 1.3f;
                result.BodyDamage = input.BaseDamage * zoneMul * 0.04f * BluntTransfer(layers, 0);
                result.PlateWear[outer.Plate] += outer.Material.WearRate * 0.1f;
                return;
            }
        }

        int stoppedAt = -1;
        float depthFraction = 0f;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            float penSq = penetration(ammo, v, l.Material.UtsMpa, Obliquity(baseObliquity, l, 85f));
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

        result.ResidualVelocityMps = 0f;
        float behind = BluntTransfer(layers, stoppedAt);
        if (result.LayersPierced > 0 || depthFraction > 0.5f)
        {
            result.Outcome = PenetrationOutcome.Partial;
            result.BodyDamage = input.BaseDamage * zoneMul * (0.12f + 0.25f * depthFraction) * MathF.Max(0.3f, behind);
        }
        else
        {
            result.Outcome = PenetrationOutcome.Stopped;
            result.BodyDamage = input.BaseDamage * zoneMul * 0.08f * behind;
        }
    }

    private static void ResolveBlade(in DamageInput input, float baseObliquity, List<Layer> layers, float zoneMul, ref DamageResult result)
    {
        float e0 = MathF.Max(1e-3f, input.KineticEnergy * (0.35f + 0.65f * Math.Clamp(input.Sharpness, 0f, 1f)));
        float e = e0;
        int stoppedAt = -1;
        float depthFraction = 0f;

        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            float cos = MathF.Max(0.25f, MathF.Cos(Obliquity(baseObliquity, l, 80f) * MathF.PI / 180f));
            float required = MathF.Max(0.01f, l.Material.CutResistance * l.Thickness / cos);
            if (e >= required)
            {
                e -= required;
                result.LayersPierced++;
                result.PlateWear[l.Plate] += l.Material.WearRate * 0.6f;
            }
            else
            {
                stoppedAt = i;
                depthFraction = e / required;
                result.PlateWear[l.Plate] += l.Material.WearRate * 0.5f * depthFraction;
                break;
            }
        }

        result.ResidualVelocityMps = 0f;
        if (stoppedAt < 0)
        {
            result.Outcome = PenetrationOutcome.Full;
            result.BodyDamage = input.BaseDamage * zoneMul * MathF.Max(0.1f, MathF.Sqrt(e / e0));
            return;
        }

        // Stopped blades hand their energy to the plate as a blunt blow, and bounce off hard surfaces.
        float behind = BluntTransfer(layers, stoppedAt);
        result.Recoil = Math.Clamp(layers[stoppedAt].Material.Hardness * (1f - depthFraction), 0f, 1f);
        if (result.LayersPierced > 0 || depthFraction > 0.5f)
        {
            result.Outcome = PenetrationOutcome.Partial;
            result.BodyDamage = input.BaseDamage * zoneMul * (0.1f + 0.3f * depthFraction) * MathF.Max(0.3f, behind);
        }
        else
        {
            result.Outcome = PenetrationOutcome.Stopped;
            result.BodyDamage = input.BaseDamage * zoneMul * 0.3f * behind;
        }
    }

    private static void ResolveBlunt(in DamageInput input, List<Layer> layers, float zoneMul, ref DamageResult result)
    {
        float transfer = BluntTransfer(layers, 0);
        result.Outcome = PenetrationOutcome.Stopped;
        result.ResidualVelocityMps = 0f;
        result.BodyDamage = input.BaseDamage * zoneMul * transfer;
        float hardness = layers[0].Material.Hardness;
        result.Recoil = input.Type == DamageType.Unarmed ? Math.Clamp(hardness * 0.8f, 0f, 1f) : Math.Clamp(hardness * 0.2f, 0f, 1f);
        result.PlateWear[layers[0].Plate] += layers[0].Material.WearRate * 0.2f * MathF.Min(2f, input.KineticEnergy / 500f);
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
