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
    private const int MostThings = 16384, MostRows = 65536, Region = MostThings * 4 + MostRows;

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
    private readonly SurfaceLightingLut? _lut;
    private readonly uint _frames;
    private readonly Dictionary<GroundLook, uint> _grounds = new();
    private uint _region, _things, _rows;

    public VulkanBuffer Buffer { get; }

    public SceneHitTable(VulkanBufferManager buffers, uint framesInFlight, SurfaceLightingLut? lut = null)
    {
        (_buffers, _frames, _lut) = (buffers, Math.Max(1u, framesInFlight), lut);
        Buffer = buffers.CreateBuffer(_frames * Region * (ulong)sizeof(Vector4), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    public void Begin(uint frame)
    {
        _region = frame % _frames * Region;
        (_things, _rows) = (0, 0);
        _grounds.Clear();
        Write(new Thing { Color = new Vector4(0.5f, 0.5f, 0.5f, 0f) }); // what there was no room for
    }

    private ulong VertexAddress(VulkanMeshAsset mesh)
    {
        if (mesh.VertexDeviceAddress == 0 && mesh.VertexBuffer.Handle != 0)
            mesh.VertexDeviceAddress = _buffers.GetBufferDeviceAddress(mesh.VertexBuffer);
        return mesh.VertexDeviceAddress;
    }

    private ulong IndexAddress(VulkanMeshAsset mesh)
    {
        if (mesh.IndexDeviceAddress == 0 && mesh.IndexBuffer.Handle != 0)
            mesh.IndexDeviceAddress = _buffers.GetBufferDeviceAddress(mesh.IndexBuffer);
        return mesh.IndexDeviceAddress;
    }

    /// <param name="posed">Where its points are now, if they aren't where the mesh has them.</param>
    public uint Add(VulkanMeshAsset mesh, ulong posed, IReadOnlyList<MaterialSlot>? slots, Vector3 color, float glow)
    {
        var thing = new Thing { Points = VertexAddress(mesh), Triangles = IndexAddress(mesh), Posed = posed, Color = new Vector4(color, glow) };
        if (slots is { Count: > 0 } && Room(slots.Count * 2, out var rows) is > 0 and var first)
        {
            (thing.Rows, thing.Count) = (first, (uint)slots.Count);
            // Each slot stores 2 vec4 rows:
            //   [2*i + 0]: (albedo.rgb, glow_or_neg_ior)
            //   [2*i + 1]: (roughness, specular, materialId + viewRoughness*0.99, translucency) — exact G-buffer RT2/RT1.a!
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot.IsGlass)
                {
                    rows[i * 2] = new Vector4(Vector3.Clamp(slot.ColorA, Vector3.Zero, Vector3.One) * (1f - 0.6f * Math.Clamp(slot.Dirty, 0f, 1f)) * (1f - 0.9f * Math.Clamp(slot.Dirt, 0f, 1f)), -slot.GlassIor);
                    rows[i * 2 + 1] = new Vector4(0.06f, 0.95f, 6f, 0f);
                }
                else
                {
                    float dirty = Math.Clamp(slot.Dirty, 0f, 1f), dirt = Math.Clamp(slot.Dirt, 0f, 1f);
                    var def = _lut != null ? _lut.Defaults(slot.Type) : new SurfaceLightingLut.SurfaceDefaults(0.5f, 0f, 0f);
                    float rough = slot.Type switch
                    {
                        SurfaceMaterial.Flesh   => 0.55f,
                        SurfaceMaterial.Metal   => 0.30f,
                        SurfaceMaterial.Leather => 0.70f,
                        SurfaceMaterial.Wood    => 0.75f,
                        SurfaceMaterial.Plaster => 0.88f,
                        SurfaceMaterial.Stone   => 0.68f,
                        SurfaceMaterial.Mud     => 0.65f,
                        SurfaceMaterial.Cloth   => 0.88f,
                        SurfaceMaterial.Mail    => 0.42f,
                        _                       => 0.40f
                    };
                    float spec = def.Specular;
                    Vector3 col = slot.ColorA * 0.6f + slot.ColorB * 0.25f + slot.ColorC * 0.15f;
                    if (dirty > 0f)
                    {
                        float g = dirty * 0.78f;
                        col = Vector3.Lerp(col, col * new Vector3(0.55f, 0.50f, 0.44f), g);
                        rough = float.Lerp(rough, 0.90f, g * 0.6f);
                        spec *= 1f - g * 0.5f;
                    }
                    if (dirt > 0f)
                    {
                        col = Vector3.Lerp(col, new Vector3(0.24f, 0.18f, 0.12f), dirt * 0.6f);
                        rough = float.Lerp(rough, 0.97f, dirt * 0.6f);
                        spec = float.Lerp(spec, 0.15f, dirt * 0.6f);
                    }
                    uint matId = Math.Min((uint)slot.Type + 1u, 15u);
                    rows[i * 2] = new Vector4(Vector3.Clamp(col, Vector3.Zero, Vector3.One), MathF.Max(glow, slot.Glow));
                    rows[i * 2 + 1] = new Vector4(Math.Clamp(rough, 0.04f, 1f), Math.Clamp(spec, 0f, 1f), matId + Math.Clamp(def.ViewRoughness, 0f, 0.99f), Math.Clamp(def.Translucency, 0f, 1f));
                }
            }
        }
        return Write(thing);
    }

    public uint AddGround(VulkanMeshAsset mesh, in GroundLook look)
    {
        var thing = new Thing
        {
            Points = VertexAddress(mesh), Triangles = IndexAddress(mesh),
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
