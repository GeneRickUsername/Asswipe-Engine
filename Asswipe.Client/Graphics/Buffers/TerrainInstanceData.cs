using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>One patch of ground (terrain.vert).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct TerrainInstanceData
{
    /// <summary>Its middle in the world. W is the sea level as a share of the height range.</summary>
    public Vector4 Middle;
    /// <summary>Its middle as the ground textures count: from the middle of the planet, less whole kilometres.</summary>
    public Vector4 Texture;
    /// <summary>From the planet's axes to the world's (a quaternion).</summary>
    public Vector4 Turn;
    /// <summary>Away from the planet's middle, along the planet's axes.</summary>
    public Vector3 Up;
    public uint BiomeBufferOffset;
    public uint BiomeCount;
    public float PlanetRadius;
    public uint InteractionTilesPerSide;
    public uint PlanetSeedHash;
    public float PlanetRelief;
    public float _pad0;
    public float _pad1;
    public float _pad2;
}
