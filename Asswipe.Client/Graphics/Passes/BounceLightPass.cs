using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Graphics;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>A space in sight: how to get into it from the camera's, and for a ship the box that what is aboard lies in.</summary>
public readonly record struct ProbeSight(int Space, SpacePose Into, ShipHull? Hull);

/// <summary>A side of a wormhole that is seen through its mouth.</summary>
/// <param name="Eye">Where it is seen from.</param>
/// <param name="Sky">The radiance of its sky.</param>
/// <param name="Sharpness">How far from there probes are close together, as a share of what it is round the camera.</param>
public readonly record struct ProbeBeyond(int Space, Vector3 Eye, Vector3 Sky, float Sharpness);

/// <summary>
/// Bounced light that is remembered where it is (<see cref="ProbeCache"/>). Pixels tell which chunks of probes they need
/// (probe_mark.comp), which is read a few frames later. Those get traced (probe_trace.comp) until they are good, and again when
/// <see cref="BounceLightSystem"/> says that something changed there. The lighting pass reads them through probes.glsl.
/// </summary>
public sealed unsafe class BounceLightPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;

    private const string TraceShader = "Assets/Shaders/probe_trace.comp", MarkShader = "Assets/Shaders/probe_mark.comp";
    private const int ProbeBytes = 64, ChunkBytes = ProbeKey.Probes * ProbeBytes, RaysPerProbe = 32;
    private const int MostJobs = 1024, MarkTile = 8;
    /// <summary>Bytes before the frames in probes.glsl's ProbePlaces.</summary>
    private static readonly int PlacesHead = 32 + sizeof(SeaLight);
    /// <summary>Room for what pixels ask for in a frame, and for what the light thrown at them does.</summary>
    private const int PixelMarks = 8192, LightMarks = 4096, Marks = 2 * PixelMarks + LightMarks;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuFrame
    {
        public Vector4 Turn, Offset, Back, BackOffset, Low, High, Eye, Sky;
        public fixed int Bases[ProbeTable.Levels * 4];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Job
    {
        public int X, Y, Z, Where;
        public uint Slot, Pass;
        public float Share, Trust;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TracePush
    {
        public int JobsAt, Jobs, MarksAt, Marks;
        public Vector4 Look, Sun;
        public int Bounces, GlassPasses;
        private readonly long _padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MarkPush
    {
        public Matrix4x4 InvViewProj;
        public Vector4 Camera;
        public int MarksAt, Marks, Frame, Tile;
    }

    /// <summary>What the windows were like when the marks of a frame were written.</summary>
    private sealed class Asked
    {
        public readonly int[] Spaces = new int[ProbeTable.Frames];
        public readonly (int X, int Y, int Z)[] Bases = new (int, int, int)[ProbeTable.Frames * ProbeTable.Levels];
        public bool Any;
    }

    public BounceLightPrototype Rules { get; private set; } = new();
    /// <summary>Off: nothing is traced and the lighting pass has only its fallback.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Share of the rays the rules allow.</summary>
    public float Effort { get; set; } = 1f;
    /// <summary>How often light bounces (<see cref="GraphicsSettings.LightBounces"/>), and how many pieces of glass it gets through.</summary>
    public (int Bounces, int GlassPasses) Limits { get; private set; } = (GraphicsSettings.Unlimited, GraphicsSettings.UsualGlassPasses);
    /// <summary>What the sea does to light from above, set by LensWaterSystem.</summary>
    public SeaLight Sea { get; set; }
    public ProbeCache Cache { get; private set; } = null!;
    public ProbeTable Table { get; } = new();
    private readonly MouthTable _mouths = new();
    private readonly List<MouthLight> _through = [], _seen = [];
    private WormholeLens _lens;
    private float _lightRadii;
    public VulkanBuffer Probes { get; private set; } = null!;
    public VulkanBuffer Entries { get; private set; } = null!;
    public VulkanBuffer Places { get; private set; } = null!;
    public VulkanBuffer Trust { get; private set; } = null!;
    /// <summary>Which mouths there are, a set for each frame in flight (mouths.glsl).</summary>
    public VulkanBuffer Mouths => _mouthSets;
    /// <summary>Where shaders say which chunks they need.</summary>
    public VulkanBuffer Asking => _marks;
    /// <summary>Chunks traced since the start (tests, console).</summary>
    public long Traced { get; private set; }

    private readonly List<ProbeSight> _sights = [];
    private readonly List<ProbeBeyond> _beyond = [];
    /// <summary>Whether what is remembered of a space was last traced as the camera's own side.</summary>
    private readonly Dictionary<int, bool> _own = new();
    private readonly Dictionary<int, Vector3> _eyes = new();
    private readonly List<ProbeChunk> _taken = [];
    private readonly HashSet<uint> _once = [];
    private VulkanBuffer _entriesStaging = null!, _marks = null!, _jobs = null!, _mouthSets = null!;
    private ComputeProgram _program = null!;
    private Asked[] _asked = [];
    private double _time;
    private int _frame;

    public void Initialize(uint framesInFlight)
    {
        uint frames = Math.Max(1u, framesInFlight);
        _asked = Enumerable.Range(0, (int)frames).Select(_ => new Asked()).ToArray();
        const BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit;
        const MemoryPropertyFlags host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        _vulkan.Vk.GetPhysicalDeviceProperties(_vulkan.PhysicalDevice, out var card);
        // The file with the rules is read later: Use can make it less, not more.
        int chunks = (int)Math.Min((ulong)Rules.Megabytes * 1024 * 1024 / ChunkBytes, card.Limits.MaxStorageBufferRange / ChunkBytes);
        Cache = new ProbeCache(chunks, Rules);
        Probes = _buffers.CreateBuffer((ulong)chunks * ChunkBytes, usage, MemoryPropertyFlags.DeviceLocalBit);
        Trust = _buffers.CreateBuffer((ulong)chunks * sizeof(float), usage, MemoryPropertyFlags.DeviceLocalBit);
        Entries = _buffers.CreateBuffer(ProbeTable.Size * sizeof(uint), usage, MemoryPropertyFlags.DeviceLocalBit);
        Places = _buffers.CreateBuffer((ulong)(PlacesHead + ProbeTable.Frames * sizeof(GpuFrame)), usage, MemoryPropertyFlags.DeviceLocalBit);
        _entriesStaging = _buffers.CreateBuffer(frames * ProbeTable.Size * sizeof(uint), BufferUsageFlags.TransferSrcBit, host);
        _marks = _buffers.CreateReadBuffer(frames * Marks * sizeof(uint), BufferUsageFlags.StorageBufferBit);
        _jobs = _buffers.CreateBuffer((ulong)(frames * MostJobs * sizeof(Job)), BufferUsageFlags.StorageBufferBit, host);
        _marks.GetMappedSpan<uint>()[..(int)(frames * Marks)].Clear();
        _mouthSets = _buffers.CreateBuffer((ulong)(frames * MouthTable.Size), BufferUsageFlags.StorageBufferBit, host);

        var cmd = _buffers.BeginSingleTimeCommands();
        foreach (var buffer in new[] { Trust, Entries, Places }) _vulkan.Vk.CmdFillBuffer(cmd, buffer.Handle, 0, Vk.WholeSize, 0);
        _buffers.EndSingleTimeCommands(cmd);

        const DescriptorType storage = DescriptorType.StorageBuffer, image = DescriptorType.CombinedImageSampler;
        _program = new ComputeProgram(_vulkan, frames, (uint)sizeof(MarkPush), DescriptorType.AccelerationStructureKhr, storage, DescriptorType.UniformBuffer, storage, storage, storage, storage, storage, storage, image, image, storage, storage);
        _program.Bind(1, _buffers.LightBuffer, _buffers.LightBufferSize);
        _program.Bind(2, _buffers.CountsBuffer, _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts));
        VulkanBuffer[] rest = [Probes, Entries, Places, Trust, _marks, _jobs];
        for (uint i = 0; i < rest.Length; i++) _program.Bind(3 + i, rest[i].Handle);
        _program.Bind(11, _ray.Hits.Buffer.Handle);
        _program.Bind(12, _mouthSets.Handle);
        _program.Load(TraceShader);
        _program.Load(MarkShader);
    }

    /// <summary>Takes other rules. The memory that is there stays.</summary>
    public void Use(BounceLightPrototype rules)
    {
        Rules = rules;
        Cache.Forget();
        Cache = new ProbeCache(Math.Min(Cache.Most, Math.Max(1, (int)((long)rules.Megabytes * 1024 * 1024 / ChunkBytes))), rules);
        for (int i = 0; i < ProbeTable.Frames; i++) Table.Leave(i);
    }

    /// <summary>Follows light only so far. All that is remembered gets traced again when that changes.</summary>
    public void Limit(int bounces, int glassPasses)
    {
        if (Limits == (bounces, glassPasses)) return;
        Limits = (bounces, glassPasses);
        Cache.DisturbAll();
    }

    /// <summary>The picture's depth and normals, whenever they are made anew.</summary>
    public void Watch(ImageView depth, ImageView normals, Sampler sampler)
    {
        _program.Bind(9, depth, sampler);
        _program.Bind(10, normals, sampler);
    }

    /// <summary>Which spaces are in sight this frame, the smallest ships first and what is round them last.</summary>
    public void Look(IReadOnlyList<ProbeSight> sights)
    {
        _sights.Clear();
        _sights.AddRange(sights.Take(ProbeTable.Sights));
    }

    /// <summary>Which sides of a wormhole are seen through its mouth, as <see cref="ProbeSide.Beyond"/> and <see cref="ProbeSide.Behind"/>.</summary>
    public void LookThrough(IReadOnlyList<ProbeBeyond> beyond)
    {
        _beyond.Clear();
        _beyond.AddRange(beyond.Take(ProbeTable.Beyond));
    }

    /// <summary>Which wormholes light can go through this frame, the nearest first.</summary>
    /// <param name="seen">As in <see cref="MouthTable.Write"/>.</param>
    public void Bend(IReadOnlyList<MouthLight> mouths, IReadOnlyList<MouthLight> seen, in WormholeLens lens, float lightRadii)
    {
        _through.Clear();
        _through.AddRange(mouths);
        _seen.Clear();
        _seen.AddRange(seen);
        (_lens, _lightRadii) = (lens, lightRadii);
    }

    /// <summary>Has the light at a place worked out, seen or not (tests, console).</summary>
    public ProbeChunk? Want(int space, Vector3 place, int level = 0) => Cache.See(ProbeKey.At(space, level, place), pixel: true, _time);

    /// <summary>Records this frame's share of the work: outside any rendering pass, after the scene for the rays, before the lighting pass.</summary>
    public void Record(CommandBuffer cmd, uint frameIndex, Vector3 camera, float seconds, in SkyLight sky, bool openSky)
    {
        _time += seconds;
        _frame++;
        uint region = frameIndex % (uint)_asked.Length;
        bool traces = Enabled && _ray.HasSceneThisFrame && _ray.Tlas.Handle.Handle != 0;
        Hear((int)region);

        _eyes.Clear();
        for (int i = 0; i < ProbeTable.Sights; i++)
        {
            if (i >= _sights.Count) { Table.Leave(i); continue; }
            Vector3 eye = _sights[i].Into.Of(camera.ToDouble()).ToFloat();
            _eyes[_sights[i].Space] = eye;
            Table.Place(i, _sights[i].Space, eye, Cache);
            Own(_sights[i].Space, true);
        }
        // These stay as they are while no mouth is in sight, so that nothing has to be looked up again when one is.
        for (int i = 0; i < _beyond.Count; i++)
        {
            Table.Place(ProbeTable.Sights + i, _beyond[i].Space, _beyond[i].Eye, Cache);
            if (_eyes.TryAdd(_beyond[i].Space, _beyond[i].Eye)) Own(_beyond[i].Space, false);
        }
        _mouths.Write(_mouthSets.GetMappedSpan<byte>().Slice((int)region * MouthTable.Size, MouthTable.Size), _through, _seen, _lens, _lightRadii, Rules.LeastBend);
        if (traces)
        {
            // Full ray budget while unseen near chunks are warming up; once steady, trace every 4th frame at 1/3 jobs
            // (~15 Hz smooth diffuse GI convergence -> cuts steady-state Bounced light compute down to ~0.7 ms!)
            bool urgent = Cache.HasUrgent(_time);
            if (urgent || (_frame & 3) == 0)
            {
                int fullJobs = Math.Clamp((int)(Rules.RaysPerFrame * Effort) / (RaysPerProbe * ProbeKey.Probes), 1, MostJobs);
                int jobs = urgent ? fullJobs : Math.Max(1, fullJobs / 3);
                Cache.Take(jobs, _time, space => _eyes.TryGetValue(space, out var eye) ? eye : null, _taken);
            }
            else _taken.Clear();
        }
        else _taken.Clear();
        foreach (var key in Cache.Gone) Table.Set(key, null);
        Cache.Gone.Clear();
        foreach (var chunk in _taken) if (chunk.Passes == 0) Table.Set(chunk.Key, chunk.Slot);

        if (_taken.Count > 0 || Table.Changed.Count > 0)
        {
            Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit);
            SendTable(cmd, region);
            SendPlaces(cmd, region, sky, openSky);
            if (_taken.Count > 0)
            {
                Barrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit);
                Trace(cmd, region, sky);
            }
            Barrier(cmd, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit);
        }
        else
        {
            // Light-weight places update only (no trace dispatch, no Fragment/Compute pre-stall!)
            Barrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.TransferBit);
            SendPlaces(cmd, region, sky, openSky);
            Barrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit);
        }
    }

    /// <summary>Asks the picture which chunks it needs: outside any rendering pass, once its depth and normals can be read.</summary>
    public void Mark(CommandBuffer cmd, uint frameIndex, in Matrix4x4 invViewProj, Vector3 camera, Extent2D picture)
    {
        if (!Enabled || _sights.Count == 0) return;
        int region = (int)(frameIndex % (uint)_asked.Length);
        Table.Copy(_asked[region].Spaces, _asked[region].Bases);
        _asked[region].Any = true;
        static uint Groups(uint pixels) => (pixels + MarkTile * 8 - 1) / (MarkTile * 8);
        _program.Run(cmd, (uint)region, MarkShader, new MarkPush { InvViewProj = invViewProj, Camera = new Vector4(camera, 0f), MarksAt = region * Marks, Marks = PixelMarks, Frame = _frame, Tile = MarkTile }, Groups(picture.Width), Groups(picture.Height));
        Barrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.HostBit);
    }

    /// <summary>Where in <see cref="Asking"/> the views through a wormhole say which chunks they need, and how many fit. After <see cref="Record"/>,
    /// before <see cref="Mark"/>.</summary>
    public (int At, int Room) AskBeyond(uint frameIndex) => ((int)(frameIndex % (uint)_asked.Length) * Marks + PixelMarks + LightMarks, PixelMarks);

    /// <summary>What a probe holds now. Waits for the graphics card (tests, console).</summary>
    public Vector4[] Read(ProbeChunk chunk, int probe)
    {
        var got = new Vector4[4];
        using var copy = _buffers.CreateBuffer(ProbeBytes, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var cmd = _buffers.BeginSingleTimeCommands();
        BufferCopy region = new() { SrcOffset = (ulong)(chunk.Slot * ProbeKey.Probes + probe) * ProbeBytes, Size = ProbeBytes };
        _vulkan.Vk.CmdCopyBuffer(cmd, Probes.Handle, copy.Handle, 1, &region);
        _buffers.EndSingleTimeCommands(cmd);
        copy.GetMappedSpan<Vector4>()[..4].CopyTo(got);
        return got;
    }

    /// <summary>Takes in what was asked for when this frame's memory was last used. The card is done with that.</summary>
    private void Hear(int region)
    {
        var asked = _asked[region];
        if (!asked.Any) return;

        // Scan 64 bits (2 uints) at a time and only zero out non-zero entries: avoids writing 82 KB of redundant
        // zeroes across PCIe every frame when >98% of the mark buffer is already zero!
        var marks = _marks.GetMappedSpan<uint>().Slice(region * Marks, Marks);
        var marks64 = MemoryMarshal.Cast<uint, ulong>(marks);
        const int pixel64 = PixelMarks / 2;
        const int light64 = LightMarks / 2;

        for (int part = 0; part < 3; part++)
        {
            _once.Clear();
            int start64 = part switch { 0 => 0, 1 => pixel64, _ => pixel64 + light64 };
            int end64   = part switch { 0 => pixel64, 1 => pixel64 + light64, _ => marks64.Length };
            bool isPixel = part != 1;
            for (int i = start64; i < end64; i++)
            {
                ulong pair = marks64[i];
                if (pair == 0) continue;
                marks64[i] = 0;
                uint m0 = (uint)pair;
                if (m0 != 0 && m0 <= ProbeTable.Size && _once.Add(m0))
                {
                    var key = ProbeTable.Read((int)m0 - 1, asked.Spaces, asked.Bases);
                    if (key.Space >= 0) Cache.See(key, pixel: isPixel, _time);
                }
                uint m1 = (uint)(pair >> 32);
                if (m1 != 0 && m1 <= ProbeTable.Size && _once.Add(m1))
                {
                    var key = ProbeTable.Read((int)m1 - 1, asked.Spaces, asked.Bases);
                    if (key.Space >= 0) Cache.See(key, pixel: isPixel, _time);
                }
            }
        }
        asked.Any = false;
    }

    /// <summary>The lamps, the air and the sky are known better for the camera's side than for one behind a wormhole. When a space goes from one to
    /// the other, its light slowly goes over as well.</summary>
    private void Own(int space, bool own)
    {
        if (_own.TryGetValue(space, out bool before) && before != own) Cache.DisturbAll(space, gradual: true);
        _own[space] = own;
    }

    /// <summary>The frame that a chunk is traced in: one whose window it is in, if there is one.</summary>
    private int FrameOf(ProbeKey key)
    {
        for (int i = 0; i < _sights.Count; i++) if (Table.Holds(i, key)) return i;
        for (int i = 0; i < _beyond.Count; i++) if (Table.Holds(ProbeTable.Sights + i, key)) return ProbeTable.Sights + i;
        int sight = _sights.FindIndex(s => s.Space == key.Space);
        return sight >= 0 ? sight : ProbeTable.Sights + _beyond.FindIndex(b => b.Space == key.Space);
    }

    private void SendTable(CommandBuffer cmd, uint region)
    {
        if (Table.Changed.Count == 0) return;
        ulong at = region * ProbeTable.Size * sizeof(uint);
        var staging = _entriesStaging.GetMappedSpan<uint>().Slice((int)region * ProbeTable.Size, ProbeTable.Size);
        var copies = new List<BufferCopy>(Table.Changed.Count);
        foreach (int row in Table.Changed)
        {
            Table.Entries.AsSpan(row * ProbeTable.Row, ProbeTable.Row).CopyTo(staging[(row * ProbeTable.Row)..]);
            ulong offset = (ulong)row * ProbeTable.Row * sizeof(uint);
            copies.Add(new BufferCopy { SrcOffset = at + offset, DstOffset = offset, Size = ProbeTable.Row * sizeof(uint) });
        }
        Table.Changed.Clear();
        fixed (BufferCopy* copy = CollectionsMarshal.AsSpan(copies)) _vulkan.Vk.CmdCopyBuffer(cmd, _entriesStaging.Handle, Entries.Handle, (uint)copies.Count, copy);
    }

    private void SendPlaces(CommandBuffer cmd, uint region, in SkyLight sky, bool openSky)
    {
        byte* data = stackalloc byte[PlacesHead + ProbeTable.Frames * sizeof(GpuFrame)];
        ((Vector4*)data)[0] = new Vector4(sky.Radiance, openSky ? 1f : 0f);
        ((Vector4*)data)[1] = new Vector4(MathF.Max(Rules.Near, 1f), Enabled ? _sights.Count : 0, region, 0f);
        *(SeaLight*)(data + 32) = Sea;
        var frames = (GpuFrame*)(data + PlacesHead);
        for (int i = 0; i < ProbeTable.Frames; i++)
        {
            frames[i] = default;
            if (i - ProbeTable.Sights is >= 0 and var past)
            {
                if (past >= _beyond.Count) continue;
                var beyond = _beyond[past];
                frames[i].Turn = frames[i].Back = Vector4.UnitW;
                frames[i].Eye = new Vector4(beyond.Eye, 0f);
                frames[i].Sky = new Vector4(beyond.Sky, MathF.Max(Rules.Near * beyond.Sharpness, 1f));
            }
            else
            {
                if (i >= _sights.Count) continue;
                static Vector4 Of(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
                var (into, back) = (_sights[i].Into, _sights[i].Into.Back);
                frames[i].Turn = Of(into.TurnFloat);
                frames[i].Offset = new Vector4(into.Offset.ToFloat(), _sights[i].Hull != null ? 1f : 0f);
                frames[i].Back = Of(back.TurnFloat);
                frames[i].BackOffset = new Vector4(back.Offset.ToFloat(), 0f);
                if (_sights[i].Hull is { } hull) (frames[i].Low, frames[i].High) = (new Vector4(hull.Center - hull.Half, 0f), new Vector4(hull.Center + hull.Half, 0f));
                frames[i].Eye = new Vector4(_eyes[_sights[i].Space], 0f);
                frames[i].Sky = new Vector4(sky.Radiance, MathF.Max(Rules.Near, 1f));
            }
            for (int level = 0; level < ProbeTable.Levels; level++)
            {
                var first = Table.Base(i, level);
                (frames[i].Bases[level * 4], frames[i].Bases[level * 4 + 1], frames[i].Bases[level * 4 + 2]) = (first.X, first.Y, first.Z);
            }
        }
        _vulkan.Vk.CmdUpdateBuffer(cmd, Places.Handle, 0, (ulong)(PlacesHead + ProbeTable.Frames * sizeof(GpuFrame)), data);
    }

    private void Trace(CommandBuffer cmd, uint region, in SkyLight sky)
    {
        var jobs = _jobs.GetMappedSpan<Job>().Slice((int)region * MostJobs, MostJobs);
        for (int i = 0; i < _taken.Count; i++)
        {
            var (chunk, key) = (_taken[i], _taken[i].Key);
            int frame = FrameOf(key);
            bool looked = _time - chunk.Looked <= Rules.SeenFor;
            jobs[i] = new Job
            {
                X = key.X, Y = key.Y, Z = key.Z, Where = frame | key.Level << 4 | (looked ? 256 : 0),
                // Which way the rays go has to go on changing where light is traced again and again.
                Slot = (uint)chunk.Slot, Pass = (uint)(chunk.Passes == 0 ? 0 : _frame & 0xFFFF), Share = ProbeCache.Share(chunk.Passes), Trust = ProbeCache.Trust(chunk.Passes + 1),
            };
            Cache.Traced(chunk);
        }
        _program.Bind(region, 0, _ray.Tlas.Handle);
        _program.Run(cmd, region, TraceShader, new TracePush
        {
            JobsAt = (int)region * MostJobs, Jobs = _taken.Count, MarksAt = (int)region * Marks + PixelMarks, Marks = LightMarks,
            Look = new Vector4(Rules.Albedo, Rules.Farthest, Rules.Buried, BitConverter.UInt32BitsToSingle(region)), Sun = new Vector4(sky.SunShare, 0f), Bounces = Limits.Bounces, GlassPasses = Limits.GlassPasses,
        }, (uint)_taken.Count);
        Traced += _taken.Count;
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags from, PipelineStageFlags to)
    {
        const AccessFlags all = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = all, DstAccessMask = to == PipelineStageFlags.HostBit ? AccessFlags.HostReadBit : all };
        _vulkan.Vk.CmdPipelineBarrier(cmd, from, to, 0, 1, &barrier, 0, null, 0, null);
    }

    public void Dispose()
    {
        _program?.Dispose();
        foreach (var buffer in new[] { Probes, Entries, Places, Trust, _entriesStaging, _marks, _jobs, _mouthSets }) buffer?.Dispose();
    }
}
