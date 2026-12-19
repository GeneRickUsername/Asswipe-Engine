using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>What sits in the chamber.</summary>
public enum ChamberState : byte
{
    Empty = 0,
    /// <summary>An unfired round: the next hammer fall fires.</summary>
    Live,
    /// <summary>A fired case that did not extract (only after a failed cycle; racking clears it).</summary>
    Spent
}

