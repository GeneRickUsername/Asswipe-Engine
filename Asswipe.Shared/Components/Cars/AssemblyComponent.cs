using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Cars;

/// <summary>Things that come with a grid when it spawns (<c>- type: Assembly</c>), such as the seat and console of a car. See AssemblySystem.</summary>
[NotReplicated]
public struct AssemblyComponent : IComponent
{
    public List<AssembledPart> Parts = new();

    public AssemblyComponent() { }
}

/// <summary>The fuel tanks of a grid come with this much fuel each (<c>- type: Fuelled</c>). Gone once they have it. See CarTankSystem.</summary>
[NotReplicated]
public struct FuelledComponent : IComponent
{
    public double Litres;
}

public sealed class AssembledPart
{
    public string Proto { get; set; } = string.Empty;
    /// <summary>In the axes of what it comes with (m), and how far it is turned to the left (degrees).</summary>
    public Vector3 At { get; set; }
    public float Turn { get; set; }
}
