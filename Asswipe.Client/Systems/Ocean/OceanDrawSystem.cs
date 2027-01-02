using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Ground;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Systems.Ocean;

/// <summary>
/// Draws the seas of the planets that have one (<see cref="OceanComponent"/>). Waves are worked out only while the camera, or an end of a wormhole
/// it looks through, is near enough to see them. From farther away the sea is a height and nothing else.
/// </summary>
public sealed class OceanDrawSystem : EntitySystem, IDisposable
{
    [Dependency] private GroundDrawSystem _drawn = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private LocalFluidPass _localFluid = default!;

    private const string Pipeline = "ocean";
    /// <summary>Seas times points they are seen from in one frame.</summary>
    private const int MostViews = 64;
    /// <summary>Ground is known this much worse than its points in <see cref="SeaDepth"/> are apart, and never better than <see cref="LeastDry"/> (m).</summary>
    private const double DryShare = 0.6;
    private const float LeastDry = 3f;

    private sealed class Sea(OceanComponent settings, PlanetGround ground, WaveSpectrum spectrum, Task<Half[]> depths, double groundLowest)
    {
        public readonly OceanComponent Settings = settings;
        public readonly PlanetGround Ground = ground;
        public readonly WaveSpectrum Spectrum = spectrum;
        public readonly Task<Half[]> Depths = depths;
        public readonly double GroundLowest = groundLowest;
        public SeaSurface? Surface;
    }

    private readonly Dictionary<Entity, Sea> _seas = new();
    private VulkanBuffer? _views;
    private SeaGrid? _fine, _coarse;
    private Sampler _sampler;
    private int _region, _used;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>After GroundDrawSystem knows which planets are drawn, and before VulkanRenderSystem draws them.</summary>
    public override int Order => -14;

    /// <summary>Whether a planet's sea is drawn. Until it is ready the ground is painted blue.</summary>
    public bool Drawn(Entity planet) => _seas.TryGetValue(planet, out var sea) && sea.Surface != null;

    /// <summary>The planet whose sea may be seen through, the one the camera is at (LensWaterSystem). The others are painted.</summary>
    public Entity Clear { get; set; } = Entity.Null;
    /// <summary>Something of that sea may be in the picture.</summary>
    public bool ClearInSight => Clear != Entity.Null && _drawn.Trees.TryGetValue(Clear, out var tree) && tree.Visible.Count > 0 && Drawn(Clear);

    /// <summary>The waves of a planet, once its sea is drawn.</summary>
    public OceanWaves? WavesOf(Entity planet) => _seas.TryGetValue(planet, out var sea) ? sea.Surface?.Waves : null;

    public override void Update(float deltaTime)
    {
        foreach (var planet in _seas.Keys.Where(e => !Core.World.IsAlive(e) || !e.Has<OceanComponent>()).ToList())
        {
            _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
            _seas[planet].Surface?.Dispose();
            _seas.Remove(planet);
        }
        foreach (var planet in _drawn.Trees.Keys)
        {
            if (!planet.Has<OceanComponent>()) continue;
            var currentGround = _ground.Soon(planet.Get<PlanetComponent>());
            if (_seas.TryGetValue(planet, out var sea) && currentGround != null && !ReferenceEquals(sea.Ground, currentGround))
            {
                _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
                sea.Surface?.Dispose();
                _seas.Remove(planet);
                sea = null;
            }
            if (sea == null)
            {
                if (currentGround is not { } ground) continue;
                if (!ground.Climate.HasWater) continue; // 0% water world: skip ocean surface completely!
                _seas[planet] = sea = Begin(planet, ground);
            }
            if (sea.Surface != null || !sea.Depths.IsCompleted || !_pipeline.DescriptorSetLayouts.TryGetValue(Pipeline, out var layout)) continue;
            var currents = _sea.CurrentsOf(planet);
            if (currents == null && sea.Settings.CurrentSpeed > 0f) continue;
            Prepare();
            sea.Surface = new SeaSurface(_vulkan, _buffers, sea.Spectrum, sea.Depths.GetAwaiter().GetResult(), currents, _views!, _localFluid, layout, _sampler);
        }
    }

    private Sea Begin(Entity planet, PlanetGround ground)
    {
        double level = ground.SeaLevelMeters;
        return new Sea(planet.Get<OceanComponent>(), ground, _sea.WavesOf(planet).Spectrum, Task.Run(() => SeaDepth.Make(ground, level)), ground.Lowest);
    }

    private unsafe void Prepare()
    {
        if (_views != null) return;
        _views = _buffers.CreateBuffer((ulong)(_vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight * MostViews * sizeof(GpuSea)), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        (_fine, _coarse) = (new SeaGrid(_buffers, 192, 320), new SeaGrid(_buffers, 64, 128));
        _sampler = SeaSurface.Repeating(_vulkan);
    }

    /// <summary>Starts a frame, and works out the waves that can be seen in it. Outside any rendering pass.</summary>
    /// <param name="from">The camera and wherever else is looked from, and in which space each of them is.</param>
    public void Record(CommandBuffer cmd, uint frame, IReadOnlyList<(int Slot, Vector3D<double> Eye)> from)
    {
        (_region, _used) = ((int)frame * MostViews, 0);
        foreach (var (planet, sea) in _seas)
        {
            if (sea.Surface == null || !_drawn.Trees.ContainsKey(planet)) continue;
            var pComp = planet.Get<PlanetComponent>();
            var g = _ground.Soon(pComp);
            double level = SeaSystem.Level(pComp, g);
            bool near = false;
            for (int i = 0; i < from.Count; i++)
            {
                if (Seen(planet, from[i].Slot, from[i].Eye, out var eye, out _))
                {
                    double localLevel = level;
                    if (g != null && g.Climate.HasVariableWaterLevels && eye.LengthSquared > 1.0)
                    {
                        float wl = g.WaterLevelAt(Vector3D.Normalize(eye));
                        if (!float.IsNaN(wl)) localLevel = pComp.Radius + wl;
                    }
                    if (Math.Abs(eye.Length - localLevel) < sea.Settings.WaveReach)
                    {
                        near = true;
                        break;
                    }
                }
            }
            sea.Surface.Record(cmd, Core.NetworkMessageManager.Clock.Now.TotalSeconds, near);
        }
    }

    /// <summary>Where the planet sees an eye from its middle, and how its axes lie in the eye's space.</summary>
    private bool Seen(Entity planet, int slot, in Vector3D<double> from, out Vector3D<double> eye, out Quaternion turn)
    {
        (eye, turn) = (default, Quaternion.Identity);
        if (!_ships.Between(_spaces.SlotOf(planet), slot, out SpacePose pose)) return false;
        var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
        (eye, turn) = (frame.In(pose.Back.Of(from)), Quaternion.Normalize(pose.TurnFloat * frame.TurnFloat));
        return true;
    }

    /// <summary>Draws the seas that are seen from a point into the g-buffer that is bound, after the ground.</summary>
    /// <param name="fromEye">View and projection for places measured from there.</param>
    /// <param name="fine">For the camera itself. Other views are small.</param>
    /// <param name="clear">What is behind <see cref="Clear"/> gets added later (SeaThroughPass).</param>
    public unsafe void Draw(CommandBuffer cmd, int slot, in Vector3D<double> from, in Matrix4X4<double> fromEye, bool fine, bool clear = false)
    {
        var vk = _vulkan.Vk;
        foreach (var (planet, tree) in _drawn.Trees)
        {
            if (_used >= MostViews || tree.Visible.Count == 0 || !_seas.TryGetValue(planet, out var sea) || sea.Surface == null || !Seen(planet, slot, from, out var eye, out var turn)) continue;
            var settings = planet.Get<PlanetComponent>();
            double level = SeaSystem.Level(settings, tree.Ground);
            double localLevel = level;
            if (tree.Ground.Climate.HasVariableWaterLevels && eye.LengthSquared > 1.0)
            {
                float wl = tree.Ground.WaterLevelAt(Vector3D.Normalize(eye));
                if (!float.IsNaN(wl)) localLevel = settings.Radius + wl;
            }
            var grid = fine && Math.Abs(eye.Length - localLevel) < sea.Settings.WaveReach ? _fine! : _coarse!;
            var view = GpuSea.From(sea.Settings, sea.Spectrum, eye, turn, level, settings.Radius + sea.GroundLowest, Math.Clamp((float)(SeaDepth.Apart(settings.Radius) * DryShare), LeastDry, 14f), Core.NetworkMessageManager.Clock.Now.TotalSeconds);
            (view.Rings, view.Spokes, view.Clear) = (grid.Rings, grid.Spokes, clear && planet == Clear ? 1u : 0u);
            uint at = (uint)(_region + _used++);
            _views!.GetMappedSpan<GpuSea>()[(int)at] = view;

            var pipeline = _pipeline.GetPipeline(Pipeline);
            var set = sea.Surface.Set;
            var viewProjection = fromEye.ToFloat();
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &set, 0, null);
            vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Matrix4x4), &viewProjection);
            vk.CmdBindIndexBuffer(cmd, grid.Indices, 0, IndexType.Uint32);
            vk.CmdDrawIndexed(cmd, grid.Count, 1, 0, 0, at);
        }
    }

    public unsafe void Dispose()
    {
        foreach (var sea in _seas.Values) sea.Surface?.Dispose();
        _seas.Clear();
        _views?.Dispose();
        _fine?.Dispose();
        _coarse?.Dispose();
        if (_sampler.Handle != 0) _vulkan.Vk.DestroySampler(_vulkan.Device, _sampler, null);
        (_views, _sampler) = (null, default);
    }
}
