using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// A hit was evaded, ducked, parried, blocked or broke a guard (or, with <see cref="DefenseOutcome.None"/>, a blade
/// bounced off hard armor with <paramref name="Force"/> of recoil). CombatActionSystem staggers the attacker on parries
/// and recoils, and the defender on guard breaks.
/// </summary>
/// <param name="Displacement">How far (m) the guard was knocked aside.</param>
/// <param name="Bound">The two stayed in contact: neither was knocked away.</param>
public record struct HitDefendedEvent(Entity Target, Entity Attacker, string Bone, DefenseOutcome Outcome, DamageType Type, float Force,
    float Displacement = 0f, bool Bound = false);
