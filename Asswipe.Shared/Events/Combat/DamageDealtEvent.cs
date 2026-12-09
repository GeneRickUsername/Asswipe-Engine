using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised by the damage pipeline after armor and the hit reaction were resolved. The body takes the damage from here:
/// BodySystem (organs), CirculationSystem (bleeding) and NerveSystem (pain). There are no hit points; whether the hit
/// killed is known once those ran (BodySystem.IsDeadOrDying, AppliedHit.Lethal).
/// </summary>
public record struct DamageDealtEvent(
    Entity Target,
    Entity Attacker,
    string Bone,
    HitZone Zone,
    DamageType Type,
    DamageResult Result);
