using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics;

/// <summary>
/// The material-ID lighting LUT (Fox Engine style): one row per material ID (RT2.B), uploaded as a uniform buffer the
/// deferred lighting pass reads (set 0, binding 7). Rows come from the <see cref="SurfaceLightingPrototype"/>s in
/// Assets/Prototypes/Materials/SurfaceLighting.yml; a row no prototype names keeps the "Default" row.
/// <para>Also hands the g-buffer the per-surface defaults it writes per pixel (specular, translucency, view-dependent
/// roughness), through the spare .w lanes of <c>GpuMaterialSlot</c>.</para>
/// </summary>
public sealed class SurfaceLightingLut : EngineClass, IDisposable
{
    [Dependency] private VulkanBufferManager _buffer = default!;

    public const int MaxRows = 16;

    /// <summary>std140 row of the LUT (48 bytes). Keep in step with <c>SurfaceLighting</c> in deferred_lighting.frag.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GpuRow
    {
        public Vector4 Specular; // rgb: dielectric specular tint, a: metalness
        public Vector4 Scatter;  // rgb: scatter colour, a: wrap at translucency 1
        public Vector4 Params;   // x: fresnel, y: diffuse kept on metal, zw: unused
    }

    /// <summary>Per-pixel defaults for one surface type.</summary>
    public readonly record struct SurfaceDefaults(float Specular, float Translucency, float ViewRoughness);

    private readonly GpuRow[] _rows = new GpuRow[MaxRows];
    private readonly SurfaceDefaults[] _surfaces = new SurfaceDefaults[MaxRows];
    private bool _loaded;

    public VulkanBuffer Buffer { get; private set; } = null!;
    public static ulong Size => (ulong)(MaxRows * Marshal.SizeOf<GpuRow>());

    public void Initialize()
    {
        Buffer = _buffer.CreateBuffer(Size, BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        FillDefaults();
        Buffer.MapAndCopy<GpuRow>(_rows);
    }

    /// <summary>Reads the prototypes the first time they are available (they load after the renderer starts).</summary>
    public void EnsureLoaded()
    {
        if (_loaded) return;
        var proto = IoCManager.TryResolve<PrototypeManager>();
        if (proto == null ||
            !proto._dataPrototypes.TryGetValue(typeof(SurfaceLightingPrototype), out var dict) || dict.Count == 0)
            return;
        _loaded = true;

        FillDefaults();
        GpuRow? fallback = null;
        foreach (var obj in dict.Values)
        {
            var p = (SurfaceLightingPrototype)obj;
            if (p.MaterialId < 0 || p.MaterialId >= MaxRows)
            {
                LogWarning($"Surface lighting '{p.ID}': materialId {p.MaterialId} is outside 0..{MaxRows - 1}.");
                continue;
            }
            var row = ToRow(p);
            _rows[p.MaterialId] = row;
            if (p.ID == "Default") fallback = row;
            if (Enum.TryParse<SurfaceMaterial>(p.ID, out var type) && (int)type < _surfaces.Length)
            {
                _surfaces[(int)type] = new SurfaceDefaults(Math.Clamp(p.Specular, 0f, 1f), Math.Clamp(p.Translucency, 0f, 1f), Math.Clamp(p.ViewRoughness, 0f, 1f));
                if (p.MaterialId != (int)type + 1)
                    LogWarning($"Surface lighting '{p.ID}' uses materialId {p.MaterialId}; the g-buffer writes {(int)type + 1} for it.");
            }
        }
        if (fallback is { } f)
            for (int i = 0; i < MaxRows; i++)
                if (!dict.Values.Any(o => ((SurfaceLightingPrototype)o).MaterialId == i)) _rows[i] = f;

        Buffer.MapAndCopy<GpuRow>(_rows);
        LogInfo($"Loaded {dict.Count} surface lighting rows.");
    }

    public SurfaceDefaults Defaults(SurfaceMaterial type) => (uint)type < (uint)_surfaces.Length ? _surfaces[(int)type] : new SurfaceDefaults(0.5f, 0f, 0f);

    public GpuRow Row(int materialId) => _rows[Math.Clamp(materialId, 0, MaxRows - 1)];

    private static GpuRow ToRow(SurfaceLightingPrototype p) => new()
    {
        Specular = new Vector4(p.SpecularTint, Math.Clamp(p.Metalness, 0f, 1f)),
        Scatter = new Vector4(p.ScatterColor, Math.Clamp(p.ScatterWrap, 0f, 1f)),
        Params = new Vector4(Math.Clamp(p.Fresnel, 0f, 1f), Math.Clamp(p.MetalDiffuse, 0f, 1f), 0f, 0f)
    };

    /// <summary>Built-in values until the YAML is read: plain dielectrics, no highlight on row 0.</summary>
    private void FillDefaults()
    {
        for (int i = 0; i < MaxRows; i++)
            _rows[i] = new GpuRow { Specular = new Vector4(i == 0 ? Vector3.Zero : Vector3.One, 0f), Scatter = new Vector4(Vector3.One, 0f), Params = new Vector4(i == 0 ? 0f : 1f, 0.3f, 0f, 0f) };
        for (int i = 0; i < _surfaces.Length; i++)
            _surfaces[i] = new SurfaceDefaults(0.5f, 0f, 0f);
    }

    public void Dispose() => Buffer?.Dispose();
}
