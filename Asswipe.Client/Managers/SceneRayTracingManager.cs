using System.Numerics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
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
    public uint TerrainId = 0;

    // Arch: Declarative query descriptions for ray tracing instance collection
    private readonly QueryDescription _meshQueryDesc = new QueryDescription()
        .WithAll<RenderMeshComponent, TransformComponent>();

    private readonly QueryDescription _terrainQueryDesc = new QueryDescription()
        .WithAll<QuadtreeComponent, TransformComponent>();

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
        TerrainId = MeshManager.GetOrLoadMesh("Assets/Models/shared_terrain_base_grid.obj");
    }

    public void BuildAccelerationStructure(CommandBuffer cmd, World world, VulkanBufferManager bufferManager, VulkanContext Vulkan)
    {
        _skinnedBlas.BeginFrame();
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
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, // lighting + radiance cascades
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
            ulong blasAddress = mesh.BlasDeviceAddress;
            if (world.Has<SkinnedMeshComponent>(e))
            {
                ref var skinned = ref world.Get<SkinnedMeshComponent>(e);
                if (skinned.PaletteValid && skinned.FinalBoneMatrices != null)
                {
                    blasAddress = _skinnedBlas.GetOrUpdate(cmd, e, meshComp.MeshId, mesh, skinned.FinalBoneMatrices, bufferManager);
                    if (blasAddress == 0) return; // can't follow the pose; better no shadow than a wrong one
                }
            }

            instances.Add(new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                InstanceCustomIndex = (uint)e.Id,
                Mask = 0xFF,
                InstanceShaderBindingTableRecordOffset = 0,
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                AccelerationStructureReference = blasAddress
            });
        });

        // 2. Collect terrain chunks sharing the single base grid BLAS using Arch query
        VulkanMeshAsset? sharedTerrainMesh = MeshManager.GetMesh(TerrainId);
        if (sharedTerrainMesh != null && sharedTerrainMesh.BlasDeviceAddress != 0)
        {
            world.Query(in _terrainQueryDesc, (Entity e, ref QuadtreeComponent node, ref TransformComponent transform) =>
            {
                instances.Add(new AccelerationStructureInstanceKHR
                {
                    Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                    InstanceCustomIndex = (uint)e.Id, // Used in RT shaders to lookup chunk height parameters
                    Mask = 0xFF,
                    InstanceShaderBindingTableRecordOffset = 1, // Separate hit group for terrain raymarching
                    Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                    AccelerationStructureReference = sharedTerrainMesh.BlasDeviceAddress
                });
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
        _skinnedBlas?.Dispose();
        Tlas?.Dispose();
        KhrAccel?.Dispose();
    }
}