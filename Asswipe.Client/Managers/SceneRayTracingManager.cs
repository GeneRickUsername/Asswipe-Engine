using System.Numerics;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Vulkan;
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
    private readonly SkinnedBlasCache _skinnedBlas;
    public VulkanMeshManager MeshManager;
    private const byte Everything = 0xFF;
    /// <summary>The patches of planet ground drawn this frame: the mesh, where it is, and what it looks like.</summary>
    public List<(uint Mesh, Matrix4x4 Place, GroundLook Look)> Ground { get; } = [];
    /// <summary>What there is to know about what a ray hits.</summary>
    public SceneHitTable Hits { get; private set; } = null!;
    private VulkanTextureManager? _textures;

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
        Hits = new SceneHitTable(IoCManager.Resolve<VulkanBufferManager>(), _vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight);
    }

    public void BuildAccelerationStructure(CommandBuffer cmd, World world, VulkanBufferManager bufferManager, VulkanContext Vulkan)
    {
        _skinnedBlas.BeginFrame();
        Hits.Begin(Vulkan.PrimaryTarget.Swapchain.CurrentFrame);
        _textures ??= IoCManager.Resolve<VulkanTextureManager>();
        AccelerationStructureInstanceKHR[] instances = GetSceneInstances(world, cmd, bufferManager);
        _skinnedBlas.EndFrame(cmd); // barrier: skinned BLAS builds -> TLAS build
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
    }

    protected AccelerationStructureInstanceKHR[] GetSceneInstances(World world, CommandBuffer cmd, VulkanBufferManager bufferManager)
    {
        var instances = new List<AccelerationStructureInstanceKHR>();

        // 1. Collect standard meshes using Arch query
        world.Query(in _meshQueryDesc, (Entity e, ref RenderMeshComponent meshComp, ref TransformComponent transform) =>
        {
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshComp.MeshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) return;

            // The shared BLAS holds the mesh's bind-pose vertices. A posed skinned mesh (valid palette) is drawn deformed
            // by the G-buffer vertex shader, so it gets its own BLAS skinned with the same palette; tracing the shared one
            // would shadow from a second, bind-pose body. An unposed skinned mesh draws in bind pose, so the shared one fits.
            ulong blasAddress = mesh.BlasDeviceAddress, posed = 0;
            if (world.Has<SkinnedMeshComponent>(e))
            {
                ref var skinned = ref world.Get<SkinnedMeshComponent>(e);
                if (skinned.PaletteValid && skinned.FinalBoneMatrices != null)
                {
                    blasAddress = _skinnedBlas.GetOrUpdate(cmd, e, meshComp.MeshId, mesh, skinned.FinalBoneMatrices, bufferManager, out posed);
                    if (blasAddress == 0) return; // can't follow the pose; better no shadow than a wrong one
                }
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

            var instance = new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                InstanceCustomIndex = Hits.Add(mesh, posed, slots, color, glow),
                Mask = Everything,
                InstanceShaderBindingTableRecordOffset = 0,
                // Shadow rays look at each triangle of what has glass on it (glass.glsl). They end at anything else at once.
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr | (slots != null && slots.Exists(s => s.IsGlass) ? GeometryInstanceFlagsKHR.ForceNoOpaqueBitKhr : 0),
                AccelerationStructureReference = blasAddress
            };
            instances.Add(instance);
            if (AlsoAt?.Invoke(transform.WorldMatrix.GetTranslation()) is not { } also) return;
            instance.Transform = ConvertToVulkanMatrix((transform.WorldMatrix * also).ToFloat());
            instances.Add(instance);
        });

        // 2. The ground of planets, exactly as it is drawn
        foreach (var (meshId, place, look) in Ground)
        {
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) continue;
            instances.Add(new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(place),
                InstanceCustomIndex = Hits.AddGround(mesh, look),
                Mask = Everything,
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                AccelerationStructureReference = mesh.BlasDeviceAddress
            });
        }

        return instances.ToArray();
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