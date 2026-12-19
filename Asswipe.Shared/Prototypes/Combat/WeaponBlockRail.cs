using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>A blocking surface along the weapon: a capsule from <see cref="Start"/> to <see cref="End"/> in the weapon's frame.</summary>
public sealed class WeaponBlockRail
{
    public string Name = "Blade";
    public Vector3 Start;
    public Vector3 End = new(0f, 0f, 0.5f);
    /// <summary>Half-thickness of the rail (m).</summary>
    public float Radius = 0.03f;
    /// <summary>Scales how much of a blocked hit the guard absorbs here (1 = the weapon's GuardAbsorb).</summary>
    public float Absorb = 1f;
    /// <summary>A hit taken on this rail in the parry window is parried (false for e.g. a grip that can only block).</summary>
    public bool CanParry = true;
}

