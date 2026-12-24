using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Result of <see cref="DamageModel.Resolve"/>.</summary>
public struct DamageResult
{
    public PenetrationOutcome Outcome;
    /// <summary>Plates in the stack (0 when unarmored).</summary>
    public int PlatesHit;
    public int LayersPierced;
    /// <summary>Obliquity at the outer surface, degrees from the normal (plate slope included).</summary>
    public float ObliquityDegrees;
    /// <summary>Speed left after the armor (projectiles; the body still has to stop it).</summary>
    public float ResidualVelocityMps;
    /// <summary>Damage dealt to the body (after the zone multiplier).</summary>
    public float BodyDamage;
    /// <summary>Linear impulse (N*s) delivered to the body; drives the hit reaction.</summary>
    public float Impulse;
    /// <summary>Direction a ricochet leaves along (world).</summary>
    public Vector3 Deflected;
    /// <summary>0..1 shock sent back into the attacker (blade bounce, fist on steel). Defense uses it for deflects.</summary>
    public float Recoil;
    /// <summary>What the hit did to the flesh (bruise, hole or cut): drives bleeding and the marks on the skin.</summary>
    public WoundKind Wound;
    /// <summary>The kind of damage that reached the body.</summary>
    public DamagePrototype? Harm;
    /// <summary>What it did in each layer of the body part, on a body that has layers.</summary>
    public LayerResult? Layers;
    /// <summary>Integrity removed from each plate in the stack, outermost first (callers apply it).</summary>
    public float[] PlateWear;

    /// <summary>How much it bleeds and hurts for its damage.</summary>
    public readonly float Bleeds => (Harm?.Bleeds ?? 1f) * (Layers?.Felt ?? 1f);
    public readonly float Pain => (Harm?.Pain ?? 1f) * (Layers?.Felt ?? 1f);

    public readonly bool Glancing => Outcome is PenetrationOutcome.Ricochet or PenetrationOutcome.Stopped;

    public override readonly string ToString() =>
        $"{Outcome} {Wound} plates {PlatesHit} layers {LayersPierced} obliq {ObliquityDegrees:0} deg, damage {BodyDamage:0.0}, impulse {Impulse:0.00} N*s, residual {ResidualVelocityMps:0} m/s, recoil {Recoil:0.00}" + (Layers == null ? "" : $", {Layers}");
}

