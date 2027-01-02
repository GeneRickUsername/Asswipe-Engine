using Asswipe.Client.Components;
using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Asswipe.Client.Managers;

public unsafe class SceneRayTracingManager : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    public KhrAccelerationStructure KhrAccel { get; }
    public VulkanTLAS Tlas { get; }
    /// <summary>The TLAS was rebuilt this frame from a non-empty scene (safe to trace).</summary>
    public bool HasSceneThisFrame { get; private set; }
    /// <summary>True only when at least one non-opaque glass instance was added to this frame's TLAS (lets shadow rays use pure hardware-opaque traversal otherwise).</summary>
    public bool HasGlassInTlas { get; private set; }
    public double LastBuildMs { get; private set; }
    private readonly SkinnedBlasCache _skinnedBlas;
    public VulkanMeshManager MeshManager;
    private const byte Everything = 0xFF;
    /// <summary>TLAS mask bit reserved for tree leaf-card canopies so canopy pixels can skip opaque self-shadowing in hardware while still casting shadows onto ground, grass, trunks, and characters.</summary>
    public const byte MaskCanopy = 0x02;
    /// <summary>The patches of planet ground drawn this frame: the mesh, where it is, and what it looks like.</summary>
    public List<(uint Mesh, Matrix4x4 Place, GroundLook Look)> Ground { get; } = [];
    /// <summary>Nearby LOD0 trees and boulders submitted this frame for hardware ray-traced shadows and GI.</summary>
    public List<(uint Mesh, Matrix4x4 Place, Vector3 Color, byte Mask)> Foliage { get; } = [];
    /// <summary>What there is to know about what a ray hits.</summary>
    public SceneHitTable Hits { get; private set; } = null!;
    private VulkanTextureManager? _textures;
    private AnimationEvaluationSystem? _animation;
    private readonly List<AccelerationStructureInstanceKHR> _instances = new();
    private readonly List<(Entity Rig, double DistSq)> _dynamicBlasCandidates = new();
    private readonly HashSet<Entity> _dynamicBlasAllowed = new();
    private readonly List<(Entity Cloth, double DistSq)> _clothBlasCandidates = new();
    private const int MostPosedClothes = 12;
    private const double ClothRange = 15.0;
    private int _lastCharacterCount;

    /// <summary>Returns true if any TLAS mesh instance's origin falls within the given world-space AABB (used to skip empty wormhole throat raycasts).</summary>
    public bool HasInstanceNear(Vector3 center, Vector3 halfExtents)
    {
        for (int i = 0; i < _instances.Count; i++)
        {
            var m = _instances[i].Transform;
            float x = m.Matrix[3], y = m.Matrix[7], z = m.Matrix[11];
            if (MathF.Abs(x - center.X) <= halfExtents.X &&
                MathF.Abs(y - center.Y) <= halfExtents.Y &&
                MathF.Abs(z - center.Z) <= halfExtents.Z)
                return true;
        }
        return false;
    }

    /// <summary>What is aboard a ship, or outside it, is there twice: in its own space, and moved by this to where the camera's space sees
    /// it. Null while there is no ship.</summary>
    public Func<Vector3D<double>, Matrix4X4<double>?>? AlsoAt { get; set; }

    // Arch: Declarative query descriptions for ray tracing instance collection
    private readonly QueryDescription _meshQueryDesc = new QueryDescription()
        .WithAll<RenderMeshComponent, TransformComponent>();

    public SceneRayTracingManager()
    {
        if (!_vulkan.Vk.TryGetDeviceExtension(_vulkan.Instance, _vulkan.Device, out KhrAccelerationStructure khrAccel))
            throw new Exception("[EngineApp] VK_KHR_acceleration_structure extension is not supported or enabled.");

        KhrAccel = khrAccel;
        Tlas = new VulkanTLAS(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, KhrAccel);
        _skinnedBlas = new SkinnedBlasCache(_vulkan.Vk, _vulkan.Device, KhrAccel);
    }

    public void Initialize(VulkanMeshManager meshManager)
    {
        MeshManager = meshManager;
        Hits = new SceneHitTable(
            IoCManager.Resolve<VulkanBufferManager>(),
            _vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight,
            IoCManager.TryResolve<Asswipe.Client.Graphics.SurfaceLightingLut>());
    }

    public void BuildAccelerationStructure(CommandBuffer cmd, World world, VulkanBufferManager bufferManager, VulkanContext Vulkan)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _skinnedBlas.BeginFrame();
        Hits.Begin(Vulkan.PrimaryTarget.Swapchain.CurrentFrame);
        _textures ??= IoCManager.Resolve<VulkanTextureManager>();
        _animation ??= IoCManager.Resolve<AnimationEvaluationSystem>();
        ReadOnlySpan<AccelerationStructureInstanceKHR> instances = GetSceneInstances(world, bufferManager);
        _skinnedBlas.EndFrame(cmd); // parallel skin + batched BLAS builds + barrier -> TLAS build
        // Nothing in the scene (main menu, between maps): still rebuild, as an empty TLAS (one inactive instance), so
        // it never keeps pointing at BLASes that have since been freed and its descriptor is always written.
        HasSceneThisFrame = instances.Length > 0;

        // 1. Upload instances and trigger TLAS build commands into the command buffer
        Tlas.Build(cmd, instances, bufferManager);

        // 2. Insert execution barrier to guarantee TLAS construction finishes before ray queries run
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
            DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
        };

        Vulkan.Vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, // lighting + light probes
            0,
            1, &barrier,
            0, null,
            0, null
        );
        LastBuildMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    protected ReadOnlySpan<AccelerationStructureInstanceKHR> GetSceneInstances(World world, VulkanBufferManager bufferManager)
    {
        _instances.Clear();
        _dynamicBlasCandidates.Clear();
        _clothBlasCandidates.Clear();
        _dynamicBlasAllowed.Clear();
        bool anyGlassInTlas = false;
        var anim = _animation;
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        // Count actual skinned character skeletons, NOT static world props/trees/ground patches!
        bool crowdScene = _lastCharacterCount > 40;
        double dynamicBlasRangeSq = crowdScene ? 25.0 * 25.0 : 80.0 * 80.0;
        int maxDynamicBlas = crowdScene ? 8 : 32;
        int characterCount = 0;

        // Pre-pass: pick the NEAREST eligible skinned characters for live posed BLAS updates so nearby characters
        // never fall back to bind-pose shadows/reflections due to arbitrary Arch chunk iteration order.
        world.Query(in _meshQueryDesc, (Entity e, ref RenderMeshComponent meshComp, ref TransformComponent transform) =>
        {
            bool cloth = world.Has<WornClothComponent>(e);
            if (!world.Has<SkinnedMeshComponent>(e) || !cloth && !world.Has<Asswipe.Shared.Components.Bones.SkeletonComponent>(e)) return;
            if (world.Has<Asswipe.Client.Systems.Combat.WeaponModelComponent>(e)) return;
            if (!cloth) characterCount++;
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshComp.MeshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) return;
            int vertCount = mesh.SkinSourceVertices?.Length ?? 0;
            if (vertCount <= 0 || vertCount > 32000) return;
            ref var skinned = ref world.Get<SkinnedMeshComponent>(e);
            if (!skinned.PaletteValid || skinned.FinalBoneMatrices == null) return;
            double distSq = (transform.WorldMatrix.GetTranslation() - eye).LengthSquared;
            if (cloth)
            {
                if (!crowdScene && distSq <= ClothRange * ClothRange) _clothBlasCandidates.Add((e, distSq));
            }
            else if (distSq <= dynamicBlasRangeSq)
                _dynamicBlasCandidates.Add((e, distSq));
        });

        // Clothes are posed for the few people next to the camera, and never in the place of a body.
        _clothBlasCandidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        for (int i = 0; i < Math.Min(MostPosedClothes, _clothBlasCandidates.Count); i++) _dynamicBlasAllowed.Add(_clothBlasCandidates[i].Cloth);

        if (_dynamicBlasCandidates.Count > maxDynamicBlas)
        {
            _dynamicBlasCandidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
            for (int i = 0; i < maxDynamicBlas; i++) _dynamicBlasAllowed.Add(_dynamicBlasCandidates[i].Rig);
        }
        else
        {
            for (int i = 0; i < _dynamicBlasCandidates.Count; i++) _dynamicBlasAllowed.Add(_dynamicBlasCandidates[i].Rig);
        }

        // 1. Collect standard meshes using Arch query
        world.Query(in _meshQueryDesc, (Entity e, ref RenderMeshComponent meshComp, ref TransformComponent transform) =>
        {
            // Skip flat architectural window glass panes from the hardware TLAS: adding 180+ ForceNoOpaqueBitKhr window panes
            // forces software any-hit ray traversal across every deferred shadow/GI/reflection ray, while sunlight passes
            // naturally through window openings and GlassPass renders full Fresnel reflection, glints & tint from glass.frag!
            if (world.Has<Asswipe.Shared.Components.Maps.BreakableWindowComponent>(e)) return;

            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshComp.MeshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) return;

            ulong blasAddress = mesh.BlasDeviceAddress, posed = 0;
            bool isWeapon = world.Has<Asswipe.Client.Systems.Combat.WeaponModelComponent>(e);
            bool isSkinned = world.Has<SkinnedMeshComponent>(e);
            // Cloth that isn't posed would stand there with its arms out. The body under it has nearly the same shadow.
            if (isSkinned && world.Has<WornClothComponent>(e) && !_dynamicBlasAllowed.Contains(e)) return;
            if (isSkinned)
            {
                ref var skinned = ref world.Get<SkinnedMeshComponent>(e);
                bool hasSkeleton = world.Has<Asswipe.Shared.Components.Bones.SkeletonComponent>(e);
                double distSq = (transform.WorldMatrix.GetTranslation() - eye).LengthSquared;
                // Only cull far-off garment/weapon sub-meshes in real 40+ character battles (never in normal scenes).
                if (crowdScene && !hasSkeleton && distSq > 50.0 * 50.0) return;
                if (crowdScene && isWeapon && distSq > 60.0 * 60.0) return;
                // Never run per-frame CPU-skinned BLAS rebuilds on high-poly weapon CAD meshes (e.g. 135k-vert m16.glb)
                // or meshes > 32k verts: their pre-built static BLAS is already accurate and costs 0.00 ms/frame!
                if (_dynamicBlasAllowed.Contains(e))
                {
                    Entity cadenceEntity = world.Has<WornClothComponent>(e) && world.Get<WornClothComponent>(e).Skin != Entity.Null
                        ? world.Get<WornClothComponent>(e).Skin : e;
                    bool skipSkin = anim != null && anim.ReusePalette(cadenceEntity);
                    blasAddress = _skinnedBlas.GetOrUpdate(e, meshComp.MeshId, mesh, skinned.FinalBoneMatrices!, bufferManager, skipSkin, out posed);
                    if (blasAddress == 0) blasAddress = mesh.BlasDeviceAddress;
                }
            }
            else if (crowdScene && isWeapon &&
                     (transform.WorldMatrix.GetTranslation() - eye).LengthSquared > 60.0 * 60.0)
            {
                return;
            }

            var color = Vector3.One;
            List<MaterialSlot>? slots = null;
            if (world.Has<MaterialComponent>(e))
            {
                ref var material = ref world.Get<MaterialComponent>(e);
                slots = material.Slots;
                if (slots is not { Count: > 0 } && material.ResourcePaths is { Count: > 0 } paths) color = _textures!.AverageOf(paths[0]);
            }
            float glow = world.Has<GlowComponent>(e) ? MathF.Max(world.Get<GlowComponent>(e).Strength, 0f) : 0f;

            bool instanceGlass = HasGlass(slots);
            if (instanceGlass) anyGlassInTlas = true;
            var instance = new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                InstanceCustomIndex = Hits.Add(mesh, posed, slots, color, glow),
                Mask = Everything,
                InstanceShaderBindingTableRecordOffset = 0,
                // Shadow rays look at each triangle of what has glass on it (glass.glsl). They end at anything else at once.
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr | (instanceGlass ? GeometryInstanceFlagsKHR.ForceNoOpaqueBitKhr : 0),
                AccelerationStructureReference = blasAddress
            };
            _instances.Add(instance);
            if (AlsoAt?.Invoke(transform.WorldMatrix.GetTranslation()) is not { } also) return;
            instance.Transform = ConvertToVulkanMatrix((transform.WorldMatrix * also).ToFloat());
            _instances.Add(instance);
        });

        // 2. The ground of planets, exactly as it is drawn
        foreach (var (meshId, place, look) in Ground)
        {
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) continue;
            _instances.Add(new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(place),
                InstanceCustomIndex = Hits.AddGround(mesh, look),
                Mask = Everything,
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                AccelerationStructureReference = mesh.BlasDeviceAddress
            });
        }

        // 3. Nearby LOD0 planetary trees & boulders for hardware ray-traced shadows and reflections
        foreach (var (meshId, place, color, mask) in Foliage)
        {
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) continue;
            _instances.Add(new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(place),
                InstanceCustomIndex = Hits.Add(mesh, 0, null, color, 0f),
                Mask = mask,
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                AccelerationStructureReference = mesh.BlasDeviceAddress
            });
        }

        _lastCharacterCount = characterCount;
        HasGlassInTlas = anyGlassInTlas;
        return CollectionsMarshal.AsSpan(_instances);
    }

    private static bool HasGlass(List<MaterialSlot>? slots)
    {
        if (slots == null) return false;
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].IsGlass) return true;
        return false;
    }

    private unsafe TransformMatrixKHR ConvertToVulkanMatrix(Matrix4x4 m)
    {
        TransformMatrixKHR vulkanTransform = default;
        float* dst = vulkanTransform.Matrix;

        dst[0] = m.M11; dst[1] = m.M21; dst[2] = m.M31; dst[3] = m.M41;
        dst[4] = m.M12; dst[5] = m.M22; dst[6] = m.M32; dst[7] = m.M42;
        dst[8] = m.M13; dst[9] = m.M23; dst[10] = m.M33; dst[11] = m.M43;

        return vulkanTransform;
    }

    public void Dispose()
    {
        Hits?.Dispose();
        _skinnedBlas?.Dispose();
        Tlas?.Dispose();
        KhrAccel?.Dispose();
    }
}