using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Combat;

/// <summary>A bullet or arrow as it meets the skin.</summary>
/// <param name="Harm">What the harm that doesn't crush is, as shares that add up to 1.</param>
/// <param name="PerJoule">Damage for each joule it loses.</param>
/// <param name="Spread">How many times the energy it loses in soft layers (a rifle bullet tumbles).</param>
/// <param name="Crushes">Share of its damage that goes on as crushing when something hard stops it.</param>
public readonly record struct LayerShot(AmmunitionComponent Ammo, float Speed, IReadOnlyDictionary<string, float> Harm, float PerJoule, float Spread, float Crushes = 0f);

/// <summary>The way a shot takes through a part.</summary>
/// <param name="RadiusMm">From the skin to the middle.</param>
/// <param name="MissMm">How far it passes from the middle.</param>
/// <param name="Slant">How much longer the way is than straight across.</param>
/// <param name="In">The side of the part it enters, in the bone's frame. Zero: any.</param>
/// <param name="Out">The side it leaves.</param>
public readonly record struct LayerPath(float RadiusMm, float MissMm = 0f, float Slant = 1f, Vector3 In = default, Vector3 Out = default);
