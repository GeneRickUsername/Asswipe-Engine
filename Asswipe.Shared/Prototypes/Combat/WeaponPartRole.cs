using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What a part of the weapon model does in the action loop.</summary>
public enum WeaponPartRole : byte
{
    /// <summary>Fixed to the weapon.</summary>
    Frame = 0,
    /// <summary>Moves back along -Z with the action's Slide channel (slide, bolt, pump).</summary>
    Slide,
    /// <summary>Drops along -Y with the Magazine channel, hidden when the gun has no magazine in.</summary>
    Magazine,
    /// <summary>Tips back with the Hammer channel.</summary>
    Hammer,
    /// <summary>Bends with the Draw channel (bow limbs, string).</summary>
    String,
}

