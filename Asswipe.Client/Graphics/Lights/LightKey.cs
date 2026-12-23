using System.Numerics;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>A light as the shaders see it. Two that are equal light everything the same.</summary>
public readonly record struct LightKey(Vector4 Position, Vector4 Direction, Vector4 Color, Vector4 Spot)
{
    public LightKey(in GpuLightData light) : this(light.PositionWS, light.DirectionWS, light.Color, light.SpotParams with { W = 0f }) { }

    /// <summary>The sun: it has no place, and shines everywhere.</summary>
    public bool Everywhere => (int)Position.W == 0;
    public Vector3 At => new(Position.X, Position.Y, Position.Z);
    public Vector3 Way => new(Direction.X, Direction.Y, Direction.Z);
    public float Range => Direction.W;
}
