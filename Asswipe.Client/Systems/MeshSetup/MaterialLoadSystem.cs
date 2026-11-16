using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Systems.MeshSetup;

public sealed partial class MaterialLoadSystem : EntitySystem
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanTextureManager _texture = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;

    public override void RegisterSystem()
    {
        World.Observer<MaterialComponent>("OnMaterialAddedOrChanged")
            .Event(Ecs.OnSet)
            .Each((entity, ref matComp) =>
            {
                if (matComp.ResourcePaths == null || matComp.ResourcePaths.Length == 0)
                {
                    LogError($"Material ResourcePaths are empty for entity {entity.Id}");
                    return;
                }

                string layoutName = matComp.DescriptorSetPrototype.Id;
                var compiledLayouts = _pipeline.CompileDescriptorSetPrototypes();
                if (!compiledLayouts.TryGetValue(layoutName, out DescriptorSetLayout layout))
                {
                    LogError($"Failed to find compiled DescriptorSetLayout for '{layoutName}'");
                    return;
                }

                DescriptorSet generatedSet = BuildDescriptorSetFromComponent(
                    matComp.DescriptorSetPrototype,
                    matComp.ResourcePaths,
                    layout
                );

                ref var mutMat = ref entity.GetMut<MaterialComponent>();
                mutMat.DescriptorSet = generatedSet;

                LogInfo($"Successfully built dynamic descriptor set for entity {entity.Id} using prototype '{matComp.DescriptorSetPrototype.Id}'");
            });
    }

    public unsafe DescriptorSet BuildDescriptorSetFromComponent(ProtoId<DescriptorSetPrototype> protoId, string[] resourcePaths, DescriptorSetLayout layout)
    {
        // 1. Fetch the prototype schema dynamically
        if (!Proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var dict) ||
            !dict.TryGetValue(protoId.Id, out var protoObj) ||
            protoObj is not DescriptorSetPrototype setProto)
        {
            throw new Exception($"[MaterialLoadSystem] DescriptorSetPrototype '{protoId}' not found!");
        }

        var bindings = setProto.Bindings;
        int count = bindings.Count;

        // 2. Allocate the Vulkan descriptor set using the prototype's layout schema
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vulkan.Vk.AllocateDescriptorSets(_vulkan.Device, &allocInfo, out DescriptorSet descriptorSet);

        // 3. Dynamically build writes matching the prototype schema and resource list
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[count];
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[count];
        DescriptorBufferInfo* bufferInfos = stackalloc DescriptorBufferInfo[count];

        int validWrites = 0;

        for (int i = 0; i < count && i < resourcePaths.Length; i++)
        {
            var bindingConfig = bindings[i];
            string path = resourcePaths[i];

            if (string.IsNullOrEmpty(path)) continue;
            if (!Enum.TryParse<DescriptorType>(bindingConfig.DescriptorType, true, out var vkType))
                continue;

            writes[validWrites] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = descriptorSet,
                DstBinding = bindingConfig.Binding,
                DescriptorCount = bindingConfig.Count,
                DescriptorType = vkType
            };

            if (vkType == DescriptorType.CombinedImageSampler)
            {
                uint texID = _texture.GetOrLoad(path);
                var texAsset = _texture.Get(texID)!;

                imageInfos[validWrites] = new DescriptorImageInfo
                {
                    ImageView = texAsset.ImageView,
                    Sampler = texAsset.Sampler,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                writes[validWrites].PImageInfo = &imageInfos[validWrites];
                validWrites++;
            }
            else if (vkType == DescriptorType.StorageBuffer || vkType == DescriptorType.StorageBufferDynamic)
            {
                // Match based on binding index or resource path name
                VulkanBuffer targetBuffer;
                if (bindingConfig.Binding == 1)
                {
                    targetBuffer = _gbuffer.TerrainInstanceSsbo;
                }
                else if (bindingConfig.Binding == 2)
                {
                    targetBuffer = _gbuffer.GlobalBiomeSsbo;
                }
                else
                {
                    throw new Exception($"[MaterialLoadSystem] Unhandled storage buffer binding index: {bindingConfig.Binding}");
                }

                bufferInfos[validWrites] = new DescriptorBufferInfo
                {
                    Buffer = targetBuffer.Handle,
                    Offset = 0,
                    Range = targetBuffer.Size
                };
                writes[validWrites].PBufferInfo = &bufferInfos[validWrites];
                validWrites++;
            }
        }

        if (validWrites > 0)
            _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, (uint)validWrites, writes, 0, null);

        return descriptorSet;
    }
}
