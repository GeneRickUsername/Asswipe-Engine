using System.Numerics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>
/// How well a chair or machine is bolted to the car or ship it stands on (<c>- type: Bolted</c>). One without this gets the defaults once a
/// car carries it, or a ship crashes with it. See CarFixtureSystem.
/// </summary>
public struct BoltedComponent : IComponent
{
    /// <summary>What its bolts take without harm, and what tears it off at once when they are whole (N). In between they are damaged.</summary>
    public float Holds = 16000f, Breaks = 45000f;
    /// <summary>What it weighs (kg), once it has come off.</summary>
    public float Mass = 80f;
    /// <summary>1: as good as new. 0: it has come off, and nothing holds it any more. As the integrity of a block.</summary>
    public float Integrity = 1f;

    [YamlIgnore] public readonly bool Broken => Integrity <= 0f;

    public BoltedComponent() { }
}

/// <summary>What pulls at the bolts of something now. Only whoever decides knows.</summary>
[NotReplicated]
public struct BoltStrainComponent : IComponent
{
    [YamlIgnore] public Asswipe.Shared.Data.Cars.BoltStrain Now;
}

/// <summary>It came off a car and hasn't come to rest yet. See TumbleSystem, which only whoever decides runs.</summary>
public struct TumblingComponent : IComponent
{
    /// <summary>No space, so that it hits everything.</summary>
    public const int Nowhere = -1;

    // Properties, not fields: nobody else needs them.
    /// <summary>The space of the car it came off, which it doesn't hit, or <see cref="Nowhere"/>.</summary>
    public int From { get; set; }
    /// <summary>m/s in the space it is in, and radians a second about its own axes.</summary>
    public Vector3 Velocity { get; set; }
    public Vector3 Turning { get; set; }
    /// <summary>Seconds it has tumbled, and seconds it has lain still.</summary>
    public float Time { get; set; }
    public float Still { get; set; }
}
