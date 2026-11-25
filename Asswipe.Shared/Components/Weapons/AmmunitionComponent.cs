namespace Asswipe.Shared.Components.Weapons;

public enum PenetrationModelKind : byte
{
    GillinghamShearPlug = 0,
    DeMarre = 1,
    PonceletDrag = 2,
    Broadhead = 3
}

/// <summary>
/// Attached to a round, casing, or fired projectile entity.
/// </summary>
public struct AmmunitionComponent : IComponent
{
    public int AmmoProfileId;
    public PenetrationModelKind PenetrationModel;

    // Physical projectile attributes
    public float ProjectileMassGrams;      // e.g. 8.0f for 9mm, 4.0f for 5.56mm, 25.0f for arrow/bolt
    public float ProjectileDiameterMm;   // e.g. 9.03f for 9mm, 5.70f for 5.56mm
    public float MuzzleVelocityMps;      // Baseline muzzle velocity (m/s)
    public float DragCoefficient;        // Aerodynamic drag factor
    public float PenetrationFactor;      // Model-specific tuning / hardness modifier

    public bool IsSpentCasing;
}