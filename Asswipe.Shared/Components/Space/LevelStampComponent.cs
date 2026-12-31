using System.Numerics;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Puts a copy of another map into this one (<c>- type: LevelStamp</c>). Only the name of the level is kept, so editing the level
/// changes every stamp of it. Without a velocity it is locked where it is, and with one it is a satellite, in a space of its own.
/// A ship, or a level that spins, always has a space of its own.
/// </summary>
public struct LevelStampComponent : IComponent
{
    /// <summary>File name in Assets/Maps.</summary>
    public string Level = string.Empty;
    /// <summary>The planet, moon or star it is counted from. Empty: it is where its Transform is.</summary>
    public string On = string.Empty;
    /// <summary>Degrees.</summary>
    public double Latitude, Longitude;
    /// <summary>How far (m) its lowest floor is over the highest ground under it, and for a satellite, its middle over the body's radius.</summary>
    public double Height;
    /// <summary>Degrees: which way its -Z looks, clockwise from north, and then how far it leans forward and to the side.</summary>
    public float Heading, Pitch, Roll;
    /// <summary>East, up and north (m/s), measured against the middle of the body and not its turning ground.</summary>
    public Vector3 Velocity;

    public LevelStampComponent() { }

    public readonly bool Moves => Velocity != Vector3.Zero;
}

/// <summary>What the game knows about a stamp while it runs. Only whoever decides has it.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct LevelStampStateComponent : IComponent
{
    /// <summary>Its number. Everything it brought carries it (<see cref="Maps.MapEntityComponent.Stamp"/>).</summary>
    public int Id;
    /// <summary>The time in the sky at which a satellite was where the stamp says.</summary>
    public double Since;
    public bool Loaded, MapInit;
    /// <summary>It can't be put there, and why was said once.</summary>
    public bool Refused;
    /// <summary>The space it lies in, or for a satellite, is.</summary>
    public int Slot;
    /// <summary>Its middle and turn in that space, and how big it is around that (m).</summary>
    public Vector3D<double> At;
    public Quaternion Turn;
    public ShipHull Hull;

    public LevelStampStateComponent() { Turn = Quaternion.Identity; }
}
