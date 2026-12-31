namespace Asswipe.Shared.Combat;

/// <summary>How each <see cref="WoundKind"/> bleeds and reaches into the body.</summary>
public static class WoundRules
{
    /// <summary>
    /// The wound a hit leaves by its damage type, unless the weapon or attack says otherwise. A hit the armor stopped
    /// (or a ricochet) only bruises.
    /// </summary>
    public static WoundKind Of(DamageType type, float sharpness, PenetrationOutcome outcome)
    {
        if (outcome is PenetrationOutcome.Stopped or PenetrationOutcome.Partial or PenetrationOutcome.Ricochet) return WoundKind.Crushing;
        return type switch
        {
            DamageType.Ballistic or DamageType.Arrow => WoundKind.Piercing,
            DamageType.Blade => WoundKind.Hacking,
            DamageType.Throwable => sharpness >= 0.5f ? WoundKind.Piercing : WoundKind.Crushing,
            _ => WoundKind.Crushing
        };
    }

    /// <summary>True for wounds that open the skin (they bleed on the outside and paint open flesh).</summary>
    public static bool IsOpen(WoundKind kind) => kind != WoundKind.Crushing;
}

