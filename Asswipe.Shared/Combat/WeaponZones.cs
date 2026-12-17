using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// Which zone of a weapon makes contact, and what it is made of. A weapon can author its <see cref="CombatWeaponPrototype.Zones"/>;
/// without them the defaults of its kind apply: a blade's edge cuts, its point (a thrust) pierces and its flat bludgeons;
/// a hammer's head and a fist bludgeon; a shield's face is a flat.
/// </summary>
public static class WeaponZones
{
    /// <summary>The zone a move strikes with.</summary>
    public static ZoneKind StrikeZone(CombatWeaponPrototype? w, AttackDefinition? atk)
    {
        if (atk?.Zone is { } z) return z;
        if (w == null || w.Kind == WeaponKind.Unarmed) return ZoneKind.Bludgeon;
        return w.Kind switch
        {
            WeaponKind.Blade => atk != null && atk.Name.Contains("Thrust", StringComparison.OrdinalIgnoreCase) ? ZoneKind.Point : ZoneKind.Edge,
            WeaponKind.Blunt => ZoneKind.Bludgeon,
            WeaponKind.Throwable => ZoneKind.Edge,
            _ => ZoneKind.Flat,
        };
    }

    /// <summary>The zone a weapon parries with (unarmed: the forearm, a bludgeon of flesh).</summary>
    public static ZoneKind ParryZone(CombatWeaponPrototype? w)
    {
        if (w == null || w.Kind == WeaponKind.Unarmed) return ZoneKind.Bludgeon;
        if (w.ParryZone is { } z) return z;
        return w.Kind == WeaponKind.Blade ? ZoneKind.Edge : ZoneKind.Flat;
    }

    /// <summary>What a weapon's zone of <paramref name="kind"/> is made of.</summary>
    public static ZoneMaterial MaterialOf(CombatWeaponPrototype? w, ZoneKind kind)
    {
        if (w == null || w.Kind == WeaponKind.Unarmed) return w != null && w.Zones.Count > 0 ? FirstOf(w, kind, ZoneMaterial.Flesh) : ZoneMaterial.Flesh;
        return FirstOf(w, kind, kind == ZoneKind.Flat && w.Kind != WeaponKind.Blade ? ZoneMaterial.Wood : ZoneMaterial.Steel);
    }

    private static ZoneMaterial FirstOf(CombatWeaponPrototype w, ZoneKind kind, ZoneMaterial fallback)
    {
        foreach (var z in w.Zones) if (z.Kind == kind) return z.Material;
        return fallback;
    }

    /// <summary>How sharp a weapon's cutting zone is (0..1): a fist or a flat has none.</summary>
    public static float SharpnessOf(CombatWeaponPrototype? w, ZoneKind kind) =>
        w == null || !ClashMath.Cuts(kind) ? 0f : Math.Clamp(w.Sharpness, 0f, 1f);
}
