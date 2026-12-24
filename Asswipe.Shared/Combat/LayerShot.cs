using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>A bullet or arrow as it meets the skin.</summary>
/// <param name="Harm">What the harm that doesn't crush is, as shares that add up to 1.</param>
/// <param name="PerJoule">Damage for each joule it loses.</param>
/// <param name="Spread">How many times the energy it loses in soft layers (a rifle bullet tumbles).</param>
public readonly record struct LayerShot(AmmunitionComponent Ammo, float Speed, IReadOnlyDictionary<string, float> Harm, float PerJoule, float Spread);

/// <summary>The way a shot takes through a part.</summary>
/// <param name="RadiusMm">From the skin to the middle.</param>
/// <param name="MissMm">How far it passes from the middle.</param>
/// <param name="Slant">How much longer the way is than straight across.</param>
public readonly record struct LayerPath(float RadiusMm, float MissMm = 0f, float Slant = 1f);
