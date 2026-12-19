using Asswipe.Shared.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>One character hit by <see cref="DamageSystem.Fire"/> or <see cref="DamageSystem.Strike"/>.</summary>
public readonly record struct AppliedHit(CharacterRayHit Hit, DamageResult Result, bool Lethal, DefenseOutcome Defense = DefenseOutcome.None);

