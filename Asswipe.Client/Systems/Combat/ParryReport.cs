using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>What the last parry did (tests, debug).</summary>
public readonly record struct ParryReport(Entity Attacker, Entity Defender, bool Parried, float Quality, float Impulse, float Peak,
    Vector3 Kick, float Recovery, ZoneKind AttackerZone, ZoneKind DefenderZone, ClashResult Clash);

