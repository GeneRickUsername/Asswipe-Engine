using Asswipe.Engine;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Graphics.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Managers;

public unsafe class SceneRayTracingManager : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    public KhrAccelerationStructure KhrAccel { get; }
    public VulkanTLAS Tlas { get; }
    public VulkanMeshManager MeshManager;
    public uint TerrainId = 0;

    public SceneRayTracingManager()
    {
        if (!_vulkan.Vk.TryGetDeviceExtension(_vulkan.Instance, _vulkan.Device, out KhrAccelerationStructure khrAccel))
            throw new Exception("[EngineApp] VK_KHR_acceleration_structure extension is not supported or enabled.");

        KhrAccel = khrAccel;
        Tlas = new VulkanTLAS(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, KhrAccel);
    }

    public void Initialize(VulkanMeshManager meshManager)
    {
        MeshManager = meshManager;
        TerrainId = MeshManager.GetOrLoadMesh("Assets/Models/shared_terrain_base_grid.obj");
    }

    public void BuildAccelerationStructure(CommandBuffer cmd, World world, VulkanBufferManager bufferManager, VulkanContext Vulkan)
    {
        Span<AccelerationStructureInstanceKHR> instances = GetSceneInstances(world);
        if (instances.IsEmpty) return;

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
            PipelineStageFlags.FragmentShaderBit,
            0,
            1, &barrier,
            0, null,
            0, null
        );
    }

    protected AccelerationStructureInstanceKHR[] GetSceneInstances(World world)
    {
        var instances = new List<AccelerationStructureInstanceKHR>();

        // 1. Collect standard meshes
        world.Query<RenderMeshComponent, TransformComponent>().Each((e, ref meshComp, ref transform) =>
        {
            VulkanMeshAsset? mesh = MeshManager.GetMesh(meshComp.MeshId);
            if (mesh == null || mesh.BlasDeviceAddress == 0) return;

            instances.Add(new AccelerationStructureInstanceKHR
            {
                Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                InstanceCustomIndex = (uint)e.Id,
                Mask = 0xFF,
                InstanceShaderBindingTableRecordOffset = 0,
                Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                AccelerationStructureReference = mesh.BlasDeviceAddress
            });
        });

        // 2. Collect terrain chunks sharing the single base grid BLAS
        VulkanMeshAsset? sharedTerrainMesh = MeshManager.GetMesh(TerrainId);
        if (sharedTerrainMesh != null && sharedTerrainMesh.BlasDeviceAddress != 0)
        {
            world.Query<QuadtreeComponent, TransformComponent>().Each((e, ref node, ref transform) =>
            {
                instances.Add(new AccelerationStructureInstanceKHR
                {
                    Transform = ConvertToVulkanMatrix(transform.WorldMatrix.ToFloat()),
                    InstanceCustomIndex = (uint)e.Id, // Used in RT shaders to lookup chunk height parameters
                    Mask = 0xFF,
                    InstanceShaderBindingTableRecordOffset = 1, // Optional: separate hit group for terrain raymarching
                    Flags = GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr,
                    AccelerationStructureReference = sharedTerrainMesh.BlasDeviceAddress
                });
            });
        }

        return instances.ToArray();
    }

    private unsafe TransformMatrixKHR ConvertToVulkanMatrix(System.Numerics.Matrix4x4 m)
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
        Tlas?.Dispose();
        KhrAccel?.Dispose();
    }
}
