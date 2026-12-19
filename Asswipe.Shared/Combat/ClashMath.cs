using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Zone against zone: what a clash does to each side. Edges and points cut, flats and fists bludgeon; flesh has a
/// little natural armor against a bludgeon and none against a cut.</summary>
public static class ClashMath
{
    /// <summary>Damage per NÂ·s of impulse for a cutting or piercing zone and for a bludgeoning one.</summary>
    public const float CutPerImpulse = 2f;
    public const float BluntPerImpulse = 1f;
    /// <summary>Share of a bludgeon flesh shrugs off (muscle, bone).</summary>
    public const float NaturalBluntArmor = 0.2f;
    /// <summary>Wear per NÂ·s on a hard zone: an edge on an edge nicks both, a bludgeon on a thin edge hurts it more.</summary>
    public const float WearPerImpulse = 0.01f;

    public static bool Cuts(ZoneKind k) => k is ZoneKind.Edge or ZoneKind.Point;

    /// <summary>
    /// <paramref name="impulse"/> is the contact impulse. Each side takes what the other's zone does: a cut from an edge or
    /// point (scaled by its <paramref name="attackerSharp"/> or <paramref name="defenderSharp"/>, 0..1), a bludgeon from
    /// anything else, the bludgeon shrugged off a little by flesh. A zone that is not flesh takes wear instead.
    /// </summary>
    public static ClashResult Resolve(ZoneKind attacker, ZoneMaterial attackerMaterial, float attackerSharp,
        ZoneKind defender, ZoneMaterial defenderMaterial, float defenderSharp, float impulse)
    {
        var r = new ClashResult { AttackerFlesh = attackerMaterial == ZoneMaterial.Flesh, DefenderFlesh = defenderMaterial == ZoneMaterial.Flesh };
        float j = MathF.Max(0f, impulse);
        // What each does to the other.
        float toDefCut = Cuts(attacker) ? j * CutPerImpulse * Math.Clamp(attackerSharp, 0.2f, 1f) : 0f;
        float toDefBlunt = Cuts(attacker) ? 0f : j * BluntPerImpulse;
        float toAtkCut = Cuts(defender) ? j * CutPerImpulse * Math.Clamp(defenderSharp, 0.2f, 1f) : 0f;
        float toAtkBlunt = Cuts(defender) ? 0f : j * BluntPerImpulse;
        // Flesh is soft: a fist hardly marks the steel it hits.
        float onDefenderSoft = r.AttackerFlesh ? 0.1f : 1f, onAttackerSoft = r.DefenderFlesh ? 0.1f : 1f;
        if (r.DefenderFlesh) { r.DefenderCut = toDefCut; r.DefenderBlunt = toDefBlunt * (1f - NaturalBluntArmor); }
        else r.DefenderWear = (toDefCut * 0.25f + toDefBlunt) * WearPerImpulse * (defender == ZoneKind.Edge ? 2f : 1f) * onDefenderSoft;
        if (r.AttackerFlesh) { r.AttackerCut = toAtkCut; r.AttackerBlunt = toAtkBlunt * (1f - NaturalBluntArmor); }
        else r.AttackerWear = (toAtkCut * 0.25f + toAtkBlunt) * WearPerImpulse * (attacker == ZoneKind.Edge ? 2f : 1f) * onAttackerSoft;
        return r;
    }
}

