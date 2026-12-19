using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

/// <summary>One enemy the character has seen: who, where it was last seen, and how long ago.</summary>
public struct AiMemory
{
    public Entity Entity;
    public Vector3D<double> Position;
    public float Age;
    public bool Visible;
    /// <summary>Lying on the floor (knocked down, out cold) when last seen, how long the brain has been beating it there,
    /// and whether it gave up on it (<see cref="AiComponent.BeatdownSeconds"/>) until it is back on its feet.</summary>
    public bool Down;
    public float DownFor;
    public bool Spared;
}

