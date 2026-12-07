using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Events.Combat;

/// <summary>Raised by the damage pipeline after armor, health and the hit reaction were resolved (HUD, sounds, AI, stats).</summary>
public record struct DamageDealtEvent(
    Entity Target,
    Entity Attacker,
    string Bone,
    HitZone Zone,
    DamageType Type,
    DamageResult Result,
    float HealthLeft,
    bool Lethal);
