using System;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Weapons;

public sealed partial class BallisticPenetrationCalculatorSystem : EntitySystem
{
    public override void RegisterSystem() { }

    public override void Update(float deltaTime) { }

    /// <summary>
    /// Estimates perforated thickness SQUARED (in mm^2) for a given projectile, impact speed (m/s),
    /// and target ultimate tensile strength (MPa) / obliquity angle (degrees).
    /// Compare against (targetThicknessMm * targetThicknessMm) to avoid square roots.
    /// </summary>
    public float ComputePenetrationMmSq(in AmmunitionComponent ammo, float impactVelocityMps, float targetUtsMpa, float obliquityDegrees = 0f)
    {
        if (impactVelocityMps <= 1f || targetUtsMpa <= 1f)
            return 0f;

        float massG = MathF.Max(ammo.ProjectileMassGrams, 0.01f);
        float diamMm = MathF.Max(ammo.ProjectileDiameterMm, 0.1f);
        float cosObliq = MathF.Max(MathF.Cos(obliquityDegrees * (MathF.PI / 180f)), 0.1f);
        float pf = ammo.PenetrationFactor;
        float pfSq = pf * pf;

        return ammo.PenetrationModel switch
        {
            // Gillingham-style shear/plug scaling: scales with KE/area and inversely with target UTS
            // Tuned/calibrated via PenetrationFactor so game ammo & materials behave predictably
            PenetrationModelKind.GillinghamShearPlug =>
                Square(pf * (massG * impactVelocityMps * impactVelocityMps) /
                (diamMm * diamMm * targetUtsMpa) * cosObliq),

            // DeMarre-style power law for thick homogeneous plates
            PenetrationModelKind.DeMarre =>
                pfSq * diamMm * diamMm *
                MathF.Max((massG * impactVelocityMps * impactVelocityMps) /
                (diamMm * diamMm * diamMm * targetUtsMpa), 0f) *
                (cosObliq * cosObliq),

            // Viscous/drag-resisted penetration (e.g., soft/intermediate media)
            PenetrationModelKind.PonceletDrag =>
                Square(pf * (massG * impactVelocityMps * impactVelocityMps) /
                ((targetUtsMpa + ammo.DragCoefficient * impactVelocityMps * impactVelocityMps) * diamMm)),

            // Bows/crossbows: low-speed cutting/momentum driven rather than high-speed shear plug
            PenetrationModelKind.Broadhead =>
                pfSq * (massG * massG * impactVelocityMps * impactVelocityMps) /
                (diamMm * diamMm * targetUtsMpa),

            _ => 0f
        };
    }

    private static float Square(float value) => value * value;
}

