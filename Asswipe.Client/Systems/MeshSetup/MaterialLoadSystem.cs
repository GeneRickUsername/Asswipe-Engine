using Asswipe.Shared.Components.Graphics;
using Arch.Core.Extensions;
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
    [Dependency] private SurfaceInteractionPass _interaction = default!;
    [Dependency] private LocalFluidPass _localFluid = default!;
    [Dependency] private VulkanMaterialManager _material = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    /// <summary>Resource names that stand for the generated planet ground texture arrays.</summary>
    public const string GroundDetailResource = "GroundDetailArray";
    public const string GroundNormalHeightResource = "GroundNormalHeightArray";

    public override void RegisterSystem() { }

    [Event]
    public void OnSet(ref ComponentSetEvent ev)
    {
        if (!ev.Entity.Has(ev.ComponentType) || ev.ComponentType != typeof(MaterialComponent))
            return;

        ref var matComp = ref ev.Entity.Get<MaterialComponent>();
        if (matComp.ResourcePaths == null || matComp.ResourcePaths.Count == 0)
        {
            // Surface-material-only components (Slots) or pre-bound procedural descriptor sets (e.g. trim sheets) need no disk loading.
            if (matComp.Slots is { Count: > 0 } || matComp.DescriptorSet.Handle != 0)
                return;

            LogError($"Material ResourcePaths are empty for entity {ev.Entity.Id}");
            return;
        }

        // Safety check: ensure procedural files are actually on disk before loading
        foreach (var path in matComp.ResourcePaths)
        {
            if (string.IsNullOrEmpty(path)) continue;

            // Built-in texture arrays are generated in memory, not loaded from a path
            if (path is GroundDetailResource or GroundNormalHeightResource or SurfaceInteractionPass.AtlasTextureResource
                or LocalFluidPass.SeaTextureResource or LocalFluidPass.WindTextureResource or LocalFluidPass.ParamsBufferResource)
                continue;

            // Skip disk checks for SSBOs or buffers since they are GPU memory objects, not files
            if (path.Contains("SSBO", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ssbo", StringComparison.OrdinalIgnoreCase))
                continue;

            string fullPath = Path.Combine(AppContext.BaseDirectory, path);
            if (!File.Exists(fullPath))
            {
                LogError($"Aborted loading: Texture file not found on disk: {path}");
                return;
            }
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

        matComp.DescriptorSet = generatedSet;
        ev.Entity.Set(matComp);
        LogInfo($" Successfully built dynamic descriptor set for entity {ev.Entity.Id} using prototype '{matComp.DescriptorSetPrototype.Id}'");
    }

    // Zero logic in Update - fully event-driven via Observer
    public override void Update(float deltaTime) { }

    public unsafe DescriptorSet BuildDescriptorSetFromComponent(ProtoId<DescriptorSetPrototype> protoId, List<string> resourcePaths, DescriptorSetLayout layout)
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

        for (int i = 0; i < count && i < resourcePaths.Count; i++)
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
                VulkanTextureAsset texAsset;
                if (path is GroundDetailResource or GroundNormalHeightResource)
                {
                    _material.EnsureGroundTextures();
                    texAsset = _texture.GetTexture(path == GroundDetailResource
                        ? _material.GroundDetailArrayId
                        : _material.GroundNormalHeightArrayId)!;
                }
                else if (path == SurfaceInteractionPass.AtlasTextureResource)
                {
                    texAsset = _interaction.AtlasTexture;
                }
                else if (path == LocalFluidPass.SeaTextureResource)
                {
                    texAsset = _localFluid.SeaTexture;
                }
                else if (path == LocalFluidPass.WindTextureResource)
                {
                    texAsset = _localFluid.WindTexture;
                }
                else
                {
                    texAsset = _texture.Get(_texture.GetOrLoad(path))!;
                }

                imageInfos[validWrites] = new DescriptorImageInfo
                {
                    ImageView = texAsset.ImageView,
                    Sampler = texAsset.Sampler,
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                writes[validWrites].PImageInfo = &imageInfos[validWrites];
                validWrites++;
            }
            else if (vkType == DescriptorType.UniformBuffer && path == LocalFluidPass.ParamsBufferResource)
            {
                bufferInfos[validWrites] = new DescriptorBufferInfo
                {
                    Buffer = _localFluid.ParamsUbo.Handle,
                    Offset = 0,
                    Range = _localFluid.ParamsUbo.Size
                };
                writes[validWrites].PBufferInfo = &bufferInfos[validWrites];
                validWrites++;
            }
            else if (vkType == DescriptorType.StorageBuffer || vkType == DescriptorType.StorageBufferDynamic)
            {
                VulkanBuffer targetBuffer;
                if (bindingConfig.Binding == 1)
                {
                    targetBuffer = _gbuffer.TerrainInstanceSsbo;
                }
                else if (bindingConfig.Binding == 2)
                {
                    targetBuffer = _gbuffer.GlobalBiomeSsbo;
                }
                else if (bindingConfig.Binding == 5)
                {
                    targetBuffer = _interaction.HashTableSsbo;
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