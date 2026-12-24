using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.Graphics;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>What the ground of a planet looks like to a ray: how high its sea is, and the colour and climate of each biome.</summary>
public readonly record struct GroundLook(float SeaLevel, Vector4[] Biomes);

/// <summary>
/// Tells the shaders what a ray has hit (hit.glsl): for each thing in the scene for the rays, where its points and triangles are, and what
/// colours it has. The number of a thing is the custom index of its instance.
/// </summary>
public sealed unsafe class SceneHitTable : IDisposable
{
    private const int MostThings = 16384, MostRows = 32768, Region = MostThings * 4 + MostRows;

    [StructLayout(LayoutKind.Sequential)]
    private struct Thing
    {
        public ulong Points, Triangles, Posed;
        public uint Rows, Count;
        public Vector4 Color; // w: how much it glows
        public uint Ground;
        public float SeaLevel;
        private readonly ulong _padding;
    }

    private readonly VulkanBufferManager _buffers;
    private readonly uint _frames;
    private readonly Dictionary<GroundLook, uint> _grounds = new();
    private uint _region, _things, _rows;

    public VulkanBuffer Buffer { get; }

    public SceneHitTable(VulkanBufferManager buffers, uint framesInFlight)
    {
        (_buffers, _frames) = (buffers, Math.Max(1u, framesInFlight));
        Buffer = buffers.CreateBuffer(_frames * Region * (ulong)sizeof(Vector4), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    public void Begin(uint frame)
    {
        _region = frame % _frames * Region;
        (_things, _rows) = (0, 0);
        _grounds.Clear();
        Write(new Thing { Color = new Vector4(0.5f, 0.5f, 0.5f, 0f) }); // what there was no room for
    }

    /// <param name="posed">Where its points are now, if they aren't where the mesh has them.</param>
    public uint Add(VulkanMeshAsset mesh, ulong posed, IReadOnlyList<MaterialSlot>? slots, Vector3 color, float glow)
    {
        var thing = new Thing { Points = _buffers.GetBufferDeviceAddress(mesh.VertexBuffer), Triangles = _buffers.GetBufferDeviceAddress(mesh.IndexBuffer), Posed = posed, Color = new Vector4(color, glow) };
        if (slots is { Count: > 0 } && Room(slots.Count, out var rows) is > 0 and var first)
        {
            (thing.Rows, thing.Count) = (first, (uint)slots.Count);
            // In w how much it glows, or how glass bends light, below 0.
            // About as much of each colour as the detail textures show.
            for (int i = 0; i < slots.Count; i++) rows[i] = slots[i].IsGlass
                ? new Vector4(Vector3.Clamp(slots[i].ColorA, Vector3.Zero, Vector3.One) * (1f - 0.6f * Math.Clamp(slots[i].Dirty, 0f, 1f)) * (1f - 0.9f * Math.Clamp(slots[i].Dirt, 0f, 1f)), -slots[i].BendIndex) // as glass.frag
                : new Vector4(slots[i].ColorA * 0.6f + slots[i].ColorB * 0.25f + slots[i].ColorC * 0.15f, MathF.Max(glow, slots[i].Glow));
        }
        return Write(thing);
    }

    public uint AddGround(VulkanMeshAsset mesh, in GroundLook look)
    {
        var thing = new Thing
        {
            Points = _buffers.GetBufferDeviceAddress(mesh.VertexBuffer), Triangles = _buffers.GetBufferDeviceAddress(mesh.IndexBuffer),
            Color = new Vector4(0.4f, 0.4f, 0.4f, 0f), Ground = 1, SeaLevel = look.SeaLevel
        };
        if (!_grounds.TryGetValue(look, out uint first))
        {
            _grounds[look] = first = Room(look.Biomes.Length, out var rows);
            if (first != 0) look.Biomes.CopyTo(rows);
        }
        if (first != 0) (thing.Rows, thing.Count) = (first, (uint)look.Biomes.Length / 2);
        return Write(thing);
    }

    /// <summary>Makes room for rows. Returns the first one, or 0 when there is none.</summary>
    private uint Room(int count, out Span<Vector4> rows)
    {
        rows = default;
        if (_rows + count > MostRows) return 0;
        uint first = _region + MostThings * 4 + _rows;
        rows = Buffer.GetMappedSpan<Vector4>().Slice((int)first, count);
        _rows += (uint)count;
        return first;
    }

    private uint Write(in Thing thing)
    {
        if (_things >= MostThings) return _region / 4;
        uint at = _region / 4 + _things++;
        Buffer.GetMappedSpan<Thing>()[(int)at] = thing;
        return at;
    }

    public void Dispose() => Buffer.Dispose();
}
