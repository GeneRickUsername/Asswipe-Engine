using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

/// <summary>What the brain is doing.</summary>
public enum AiState : byte
{
    /// <summary>Sweeping its look across its view, nothing in memory.</summary>
    Scan = 0,
    /// <summary>Heading for where it last saw an enemy.</summary>
    Chase,
    /// <summary>In reach: trading blows, guarding against the enemy's.</summary>
    Fight,
    /// <summary>Got to where the enemy was and it is gone: looking around before it forgets.</summary>
    Search,
}

