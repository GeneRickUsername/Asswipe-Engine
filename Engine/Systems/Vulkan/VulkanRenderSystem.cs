using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Mesh;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Pipelines;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Systems.Vulkan;

public sealed partial class VulkanRenderSystem : EntitySystem
{
    // Helper struct to bundle entities in the current archetype chunk for sorting
    private readonly struct RenderBatchItem
    {
        public readonly Entity Entity;
        public readonly uint MeshId;
        public readonly uint MaterialId;
        public readonly int Index;

        public RenderBatchItem(Entity entity, uint meshId, uint materialId, int index)
        {
            Entity = entity;
            MeshId = meshId;
            MaterialId = materialId;
            Index = index;
        }
    }

    public override void RegisterSystem(World world)
    {
        var vk = world.Get<EngineContext>().Vk;
        var meshManager = world.Get<EngineContext>().MeshManager;
        var materialManager = world.Get<EngineContext>().MaterialManager;

        world.System<TransformComponent, RenderMeshComponent>("VulkanRenderPass")
            .Kind<RenderPipeline>()
            .Iter((Iter it, Span<TransformComponent> transforms, Span<RenderMeshComponent> meshComps) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                RenderFrameContextComponent ctx = world.Get<RenderFrameContextComponent>();
                if (ctx.MeshPipeline.Handle == 0 || ctx.MeshPipelineLayout.Handle == 0) return;

                CommandBuffer cmd = ctx.CommandBuffer;
                int count = it.Count();
                if (count == 0) return;

                unsafe
                {
                    // 1. Bind Pipeline ONCE per batch iteration
                    vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, ctx.MeshPipeline);

                    // 2. Sort entities in this iterator chunk by Mesh ID then Material ID
                    Span<RenderBatchItem> items = count <= 256
                        ? stackalloc RenderBatchItem[count]
                        : new RenderBatchItem[count];

                    for (int i = 0; i < count; i++)
                    {
                        Entity e = it.Entity(i);
                        uint meshId = meshComps[i].MeshId;
                        uint materialId = e.Has<MaterialComponent>() ? e.Get<MaterialComponent>().MaterialId : 0;
                        items[i] = new RenderBatchItem(e, meshId, materialId, i);
                    }

                    // Sort by MeshId, then MaterialId to minimize pipeline state swaps
                    items.Sort((a, b) =>
                    {
                        int meshCompare = a.MeshId.CompareTo(b.MeshId);
                        return meshCompare != 0 ? meshCompare : a.MaterialId.CompareTo(b.MaterialId);
                    });

                    // 3. Track current GPU bindings to avoid redundant Vulkan API state updates
                    uint lastMeshId = uint.MaxValue;
                    DescriptorSet lastMaterialSet = default;
                    DescriptorSet lastBoneSet = default;

                    for (int i = 0; i < count; i++)
                    {
                        ref readonly var item = ref items[i];
                        Entity e = item.Entity;
                        ref readonly var transform = ref transforms[item.Index];

                        VulkanMeshAsset? mesh = meshManager.GetMesh(item.MeshId);
                        if (mesh == null) continue;

                        // =========================================================================
                        // A. BIND VERTEX / INDEX BUFFERS (Only if Mesh changed)
                        // =========================================================================
                        if (item.MeshId != lastMeshId)
                        {
                            Buffer vBuffer = mesh.VertexBuffer;
                            ulong offset = 0;
                            vk.CmdBindVertexBuffers(cmd, 0, 1, &vBuffer, &offset);
                            vk.CmdBindIndexBuffer(cmd, mesh.IndexBuffer, 0, IndexType.Uint32);
                            lastMeshId = item.MeshId;
                        }

                        // =========================================================================
                        // B. BIND DESCRIPTOR SETS (Only if Material/Bone Set changed)
                        // =========================================================================
                        DescriptorSet currentMaterialSet = materialManager.DefaultMaterialDescriptorSet;
                        if (item.MaterialId != 0)
                        {
                            VulkanMaterialAsset? matAsset = materialManager.Get(item.MaterialId);
                            if (matAsset != null)
                                currentMaterialSet = matAsset.MaterialDescriptorSet;
                        }

                        DescriptorSet currentBoneSet = e.Has<SkinnedMeshComponent>()
                            ? e.GetMut<SkinnedMeshComponent>().SkinningDescriptorSet
                            : materialManager.DefaultBoneDescriptorSet;

                        if (currentMaterialSet.Handle != lastMaterialSet.Handle || currentBoneSet.Handle != lastBoneSet.Handle)
                        {
                            DescriptorSet* descriptorSets = stackalloc DescriptorSet[2];
                            descriptorSets[0] = currentMaterialSet;
                            descriptorSets[1] = currentBoneSet;

                            vk.CmdBindDescriptorSets(
                                cmd,
                                PipelineBindPoint.Graphics,
                                ctx.MeshPipelineLayout,
                                0,
                                2,
                                descriptorSets,
                                0,
                                null
                            );

                            lastMaterialSet = currentMaterialSet;
                            lastBoneSet = currentBoneSet;
                        }

                        // =========================================================================
                        // C. PUSH CONSTANTS & DRAW
                        // =========================================================================
                        Matrix4x4* pushData = stackalloc Matrix4x4[2];
                        pushData[0] = transform.WorldMatrix;
                        pushData[1] = ctx.ViewProjectionMatrix;

                        vk.CmdPushConstants(
                            cmd,
                            ctx.MeshPipelineLayout,
                            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                            0,
                            (uint)(sizeof(Matrix4x4) * 2),
                            pushData
                        );

                        vk.CmdDrawIndexed(cmd, mesh.IndexCount, 1, 0, 0, 0);
                    }
                }
            });
    }
}