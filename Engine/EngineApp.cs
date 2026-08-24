using System.Numerics;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenAL;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Asswipe.Engine;

public abstract class EngineApp : IDisposable
{
    protected IWindow Window { get; }
    protected VulkanContext Vulkan { get; private set; } = null!;
    protected WindowTarget PrimaryTarget { get; private set; } = null!;
    protected VulkanDepthTarget DepthTarget { get; private set; } = null!;
    protected VulkanMeshManager MeshManager { get; private set; } = null!;
    protected VulkanMaterialManager MaterialManager { get; private set; } = null!;
    protected VulkanTextureManager TextureManager { get; private set; } = null!;

    // Pipelines
    protected VulkanPipelineBuilder StandardPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder TextPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder GBufferPipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder StencilLightVolumePipelineBuilder { get; private set; } = null!;
    protected VulkanPipelineBuilder DeferredLightingPipelineBuilder { get; private set; } = null!;

    // G-Buffer Render Targets (Fox Engine 3-RT Layout)
    protected VulkanRenderTarget GBufferRT0 { get; private set; } = null!; // Albedo + Decal Mask
    protected VulkanRenderTarget GBufferRT1 { get; private set; } = null!; // Normals + Cubemap Mask
    protected VulkanRenderTarget GBufferRT2 { get; private set; } = null!; // Roughness, Opacity, Material ID, Specular Intensity

    // Descriptor Layouts & Sets
    protected DescriptorSetLayout DeferredSet0Layout { get; private set; }
    protected DescriptorSetLayout GBufferMaterialSet1Layout { get; private set; }
    protected DescriptorSetLayout EmptySet0Layout { get; private set; }

    protected DescriptorPool DeferredDescriptorPool { get; private set; }
    protected DescriptorSet DeferredDescriptorSet { get; private set; }
    protected Sampler GBufferSampler { get; private set; }

    // Dummy Buffer for SH Coefficients UBO (Binding 4)
    protected Silk.NET.Vulkan.Buffer ShBuffer { get; private set; }
    protected DeviceMemory ShBufferMemory { get; private set; }

    protected Core Core { get; private set; } = null!;
    protected IInputContext InputContext { get; private set; } = null!;

    public EngineApp(string title = "Asswipe Engine", int width = 1280, int height = 720)
    {
        var options = WindowOptions.DefaultVulkan;
        options.Size = new Vector2D<int>(width, height);
        options.Title = title;

        Window = Silk.NET.Windowing.Window.Create(options);

        Window.Load += InternalLoad;
        Window.Update += InternalUpdate;
        Window.Render += InternalRender;
        Window.Closing += InternalClosing;
    }

    public void Run() => Window.Run();

    private Sampler _linearSampler;

    public unsafe void InitSamplers(Vk vk, Silk.NET.Vulkan.Device device)
    {
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipLodBias = 0.0f,
            AnisotropyEnable = false,
            MaxAnisotropy = 1.0f,
            CompareEnable = false,
            CompareOp = CompareOp.Always,
            MinLod = 0.0f,
            MaxLod = 1.0f,
            BorderColor = BorderColor.FloatOpaqueBlack,
            UnnormalizedCoordinates = false
        };

        fixed (Sampler* pSampler = &_linearSampler)
        {
            if (vk.CreateSampler(device, &samplerInfo, null, pSampler) != Result.Success)
            {
                throw new Exception("Failed to create Vulkan linear sampler!");
            }
        }
    }

    public unsafe void CleanupSamplers(Vk vk, Silk.NET.Vulkan.Device device)
    {
        if (_linearSampler.Handle != 0)
        {
            vk.DestroySampler(device, _linearSampler, null);
            _linearSampler = default;
        }
    }

    private unsafe uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        PhysicalDeviceMemoryProperties memProperties;
        Vulkan.Vk.GetPhysicalDeviceMemoryProperties(Vulkan.PhysicalDevice, &memProperties);

        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1 << i)) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
            {
                return (uint)i;
            }
        }

        throw new Exception("Failed to find suitable memory type!");
    }

    private unsafe void CreateShBuffer()
    {
        ulong bufferSize = 256; // Allocate dummy space for SH UBO

        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = bufferSize,
            Usage = BufferUsageFlags.UniformBufferBit,
            SharingMode = SharingMode.Exclusive
        };

        Silk.NET.Vulkan.Buffer buffer;
        if (Vulkan.Vk.CreateBuffer(Vulkan.Device, &bufferInfo, null, &buffer) != Result.Success)
        {
            throw new Exception("Failed to create SH buffer!");
        }
        ShBuffer = buffer;

        MemoryRequirements memRequirements;
        Vulkan.Vk.GetBufferMemoryRequirements(Vulkan.Device, ShBuffer, &memRequirements);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memRequirements.Size,
            MemoryTypeIndex = FindMemoryType(memRequirements.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        DeviceMemory memory;
        if (Vulkan.Vk.AllocateMemory(Vulkan.Device, &allocInfo, null, &memory) != Result.Success)
        {
            throw new Exception("Failed to allocate SH buffer memory!");
        }
        ShBufferMemory = memory;

        Vulkan.Vk.BindBufferMemory(Vulkan.Device, ShBuffer, ShBufferMemory, 0);
    }

    private unsafe void InternalLoad()
    {
        Vulkan = new VulkanContext(Window.Title, Window);
        PrimaryTarget = Vulkan.Targets[0];

        InputContext = Window.CreateInput();
        Input.RegisterWindow(InputContext);

        PrimaryTarget.Swapchain.OnSwapchainResized += RecreateGBufferTargets;
        Window.FramebufferResize += OnFramebufferResize;

        // 1. Create Descriptor Set Layouts first
        DeferredSet0Layout = FoxPipelineFactory.CreateDeferredLightingDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        GBufferMaterialSet1Layout = FoxPipelineFactory.CreateGBufferMaterialDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);
        EmptySet0Layout = FoxPipelineFactory.CreateEmptyDescriptorSetLayout(Vulkan.Vk, Vulkan.Device);

        // Create dummy SH Uniform Buffer for binding 4
        CreateShBuffer();

        // Create Sampler for reading G-Buffer attachments
        SamplerCreateInfo samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Nearest
        };

        Sampler sampler;
        Vulkan.Vk.CreateSampler(Vulkan.Device, &samplerInfo, null, &sampler);
        GBufferSampler = sampler;

        // Allocate Descriptor Pool and Descriptor Set for Deferred Lighting (4 Samplers + 1 UBO)
        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[2];
        poolSizes[0] = new DescriptorPoolSize
        {
            Type = DescriptorType.CombinedImageSampler,
            DescriptorCount = 4
        };
        poolSizes[1] = new DescriptorPoolSize
        {
            Type = DescriptorType.UniformBuffer,
            DescriptorCount = 1
        };

        DescriptorPoolCreateInfo poolCreateInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 2,
            PPoolSizes = poolSizes
        };

        DescriptorPool pool;
        Vulkan.Vk.CreateDescriptorPool(Vulkan.Device, &poolCreateInfo, null, &pool);
        DeferredDescriptorPool = pool;

        DescriptorSetLayout layout = DeferredSet0Layout;
        DescriptorSetAllocateInfo allocInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = DeferredDescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        DescriptorSet set;
        Vulkan.Vk.AllocateDescriptorSets(Vulkan.Device, &allocInfo, &set);
        DeferredDescriptorSet = set;

        // 2. Instantiate Managers with Vulkan Context parameters
        MeshManager = new VulkanMeshManager(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice);
        TextureManager = new VulkanTextureManager(Vulkan);
        MaterialManager = new VulkanMaterialManager(Vulkan, TextureManager, GBufferMaterialSet1Layout);

        // 3. Instantiate Core with all managers
        Core = new Core(Vulkan.Vk, MeshManager, TextureManager, MaterialManager, "Assets/Prototypes");

        using var compiler = new RuntimeShaderCompiler();

        byte[] vertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/shader.vert", ShaderKind.VertexShader);
        byte[] fragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/shader.frag", ShaderKind.FragmentShader);

        byte[] textVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/text.vert", ShaderKind.VertexShader);
        byte[] textFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/text.frag", ShaderKind.FragmentShader);

        byte[] gbufferVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.vert", ShaderKind.VertexShader);
        byte[] gbufferFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/gbuffer.frag", ShaderKind.FragmentShader);

        byte[] lightVolVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/light_volume.vert", ShaderKind.VertexShader);
        byte[] deferredVertSpirv = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.vert", ShaderKind.VertexShader);
        byte[] deferredFragSpirv = compiler.LoadShaderFromFile("Assets/Shaders/deferred_lighting.frag", ShaderKind.FragmentShader);

        Format colorFormat = PrimaryTarget.Swapchain.ImageFormat;
        Format depthFormat = Vulkan.FindDepthFormat();
        Format[] gBufferFormats = new[] { Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm };

        StandardPipelineBuilder = FoxPipelineFactory.CreateStandard3DPipeline(
            Vulkan.Vk, Vulkan.Device, vertSpirv, fragSpirv, colorFormat, depthFormat
        );

        TextPipelineBuilder = FoxPipelineFactory.Create3DTextPipeline(
            Vulkan.Vk, Vulkan.Device, textVertSpirv, textFragSpirv, depthFormat, gBufferFormats
        );

        GBufferPipelineBuilder = FoxPipelineFactory.CreateGBufferPipeline(
            Vulkan.Vk, Vulkan.Device, gbufferVertSpirv, gbufferFragSpirv, depthFormat, gBufferFormats,
            new[] { EmptySet0Layout, GBufferMaterialSet1Layout }
        );

        StencilLightVolumePipelineBuilder = FoxPipelineFactory.CreateStencilLightVolumePipeline(
            Vulkan.Vk, Vulkan.Device, lightVolVertSpirv, depthFormat,
            new[] { DeferredSet0Layout }
        );

        DeferredLightingPipelineBuilder = FoxPipelineFactory.CreateDeferredLightingPipeline(
            Vulkan.Vk, Vulkan.Device, deferredVertSpirv, deferredFragSpirv, colorFormat,
            new[] { DeferredSet0Layout }
        );

        RecreateGBufferTargets(PrimaryTarget.Swapchain.Extent);

        OnStartup();
    }

    private void InternalUpdate(double deltaTime)
    {
        float dt = (float)deltaTime;
        OnUpdate(dt);
        Input.Update();
    }

    private unsafe void InternalRender(double deltaTime)
    {
        if (Window.FramebufferSize.X == 0 || Window.FramebufferSize.Y == 0) return;

        var swapchain = PrimaryTarget.Swapchain;

        if (!swapchain.BeginFrame(out CommandBuffer cmd)) return;

        // Viewport and Scissor setup
        Viewport viewport = new Viewport { X = 0, Y = 0, Width = swapchain.Extent.Width, Height = swapchain.Extent.Height, MinDepth = 0.0f, MaxDepth = 1.0f };
        Vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new Rect2D { Extent = swapchain.Extent };
        Vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // =========================================================================
        // PASS 1: G-BUFFER BASE PASS (Opaque Geometry -> RT0, RT1, RT2, Depth/Stencil)
        // =========================================================================
        Format depthFormat = DepthTarget.Format;
        ImageAspectFlags depthAspectFlags = FoxPipelineFactory.GetDepthAspectFlags(depthFormat);
        bool hasStencil = FoxPipelineFactory.HasStencilComponent(depthFormat);

        TransitionImageLayout(cmd, GBufferRT0.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        TransitionImageLayout(cmd, GBufferRT1.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        TransitionImageLayout(cmd, GBufferRT2.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        TransitionImageLayout(cmd, DepthTarget.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, depthAspectFlags);

        RenderingAttachmentInfo* gBufferAttachments = stackalloc RenderingAttachmentInfo[3];
        ClearValue colorClear = new ClearValue { Color = new ClearColorValue(0.0f, 0.0f, 0.0f, 0.0f) };

        gBufferAttachments[0] = CreateAttachmentInfo(GBufferRT0.ImageView, ImageLayout.ColorAttachmentOptimal, colorClear);
        gBufferAttachments[1] = CreateAttachmentInfo(GBufferRT1.ImageView, ImageLayout.ColorAttachmentOptimal, colorClear);
        gBufferAttachments[2] = CreateAttachmentInfo(GBufferRT2.ImageView, ImageLayout.ColorAttachmentOptimal, colorClear);

        RenderingAttachmentInfo depthStencilAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = DepthTarget.ImageView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
        };

        RenderingInfo gBufferPassInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 3,
            PColorAttachments = gBufferAttachments,
            PDepthAttachment = &depthStencilAttachment,
            PStencilAttachment = hasStencil ? &depthStencilAttachment : null
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &gBufferPassInfo);

        // Compute Matrices
        float aspectRatio = (float)swapchain.Extent.Width / swapchain.Extent.Height;
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, aspectRatio, 0.1f, 100f);
        proj.M22 *= -1; // Vulkan Y-flip correction

        Core.World.Set(new RenderFrameContextComponent
        {
            CommandBuffer = cmd,
            MeshPipeline = GBufferPipelineBuilder.Pipeline,
            MeshPipelineLayout = GBufferPipelineBuilder.PipelineLayout,
            TextPipeline = TextPipelineBuilder.Pipeline,
            TextPipelineLayout = TextPipelineBuilder.PipelineLayout,
            ViewProjectionMatrix = view * proj,
            ViewportHeight = (int)swapchain.Extent.Height,
            ViewportWidth = (int)swapchain.Extent.Width,
            LightBufferContext = new()
            {
                ActiveLightCount = 0,
                ActiveProbeCount = 0,
                MaxLights = 10,
                MaxProbes = 500,
            }
        });

        // Run ECS Draw Calls for G-Buffer Base Pass
        Core.Tick((float)deltaTime);

        Vulkan.Vk.CmdEndRendering(cmd);

        // =========================================================================
        // PASS 2: DEFERRED LIGHTING RESOLVE (Swapchain Output)
        // =========================================================================
        TransitionImageLayout(cmd, GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        TransitionImageLayout(cmd, GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        TransitionImageLayout(cmd, GBufferRT2.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        TransitionImageLayout(cmd, DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, depthAspectFlags);
        TransitionImageLayout(cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);

        RenderingAttachmentInfo lightingAttachment = CreateAttachmentInfo(
            swapchain.SwapchainImageViews[swapchain.ImageIndex],
            ImageLayout.ColorAttachmentOptimal,
            new ClearValue { Color = new ClearColorValue(0.0f, 0.0f, 0.0f, 1.0f) }
        );

        RenderingInfo deferredLightingPassInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = swapchain.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &lightingAttachment,
            PDepthAttachment = null,
            PStencilAttachment = null
        };

        Vulkan.Vk.CmdBeginRendering(cmd, &deferredLightingPassInfo);

        Vulkan.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, DeferredLightingPipelineBuilder.Pipeline);

        if (DeferredDescriptorSet.Handle != 0)
        {
            DescriptorSet set0 = DeferredDescriptorSet;
            Vulkan.Vk.CmdBindDescriptorSets(
                cmd,
                PipelineBindPoint.Graphics,
                DeferredLightingPipelineBuilder.PipelineLayout,
                0,
                1,
                &set0,
                0,
                null
            );

            Vulkan.Vk.CmdDraw(cmd, 3, 1, 0, 0);
        }

        Vulkan.Vk.CmdEndRendering(cmd);

        // =========================================================================
        // PRESENTATION
        // =========================================================================
        TransitionImageLayout(cmd, swapchain.SwapchainImages[swapchain.ImageIndex], ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);

        swapchain.EndFrame(cmd);
    }

    private RenderingAttachmentInfo CreateAttachmentInfo(ImageView imageView, ImageLayout layout, ClearValue clearValue)
    {
        return new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = imageView,
            ImageLayout = layout,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = clearValue
        };
    }

    private unsafe void TransitionImageLayout(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout, ImageAspectFlags aspectMask = ImageAspectFlags.ColorBit)
    {
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = aspectMask,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        };

        PipelineStageFlags sourceStage;
        PipelineStageFlags destinationStage;

        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.None;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            sourceStage = PipelineStageFlags.TopOfPipeBit;
            destinationStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (oldLayout == ImageLayout.DepthStencilAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit;
        }
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.PresentSrcKhr)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.None;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.BottomOfPipeBit;
        }
        else if (newLayout == ImageLayout.DepthAttachmentOptimal || newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            barrier.SrcAccessMask = oldLayout == ImageLayout.DepthStencilAttachmentOptimal ? AccessFlags.DepthStencilAttachmentWriteBit : AccessFlags.None;
            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
            sourceStage = oldLayout == ImageLayout.Undefined ? PipelineStageFlags.TopOfPipeBit : PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
            destinationStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        }
        else
        {
            throw new InvalidOperationException($"[Vulkan] Unsupported layout transition: {oldLayout} -> {newLayout}");
        }

        Vulkan.Vk.CmdPipelineBarrier(cmd, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private unsafe void RecreateGBufferTargets(Extent2D extent)
    {
        DepthTarget?.Dispose();
        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();

        Format depthFormat = Vulkan.FindDepthFormat();

        DepthTarget = new VulkanDepthTarget(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, extent, depthFormat);
        GBufferRT0 = new VulkanRenderTarget(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT1 = new VulkanRenderTarget(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT2 = new VulkanRenderTarget(Vulkan.Vk, Vulkan.Device, Vulkan.PhysicalDevice, extent, Format.R8G8B8A8Unorm);

        if (DeferredDescriptorSet.Handle != 0)
        {
            DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[4];

            imageInfos[0] = new DescriptorImageInfo
            {
                Sampler = GBufferSampler,
                ImageView = GBufferRT0.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imageInfos[1] = new DescriptorImageInfo
            {
                Sampler = GBufferSampler,
                ImageView = GBufferRT1.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imageInfos[2] = new DescriptorImageInfo
            {
                Sampler = GBufferSampler,
                ImageView = GBufferRT2.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            imageInfos[3] = new DescriptorImageInfo
            {
                Sampler = GBufferSampler,
                ImageView = DepthTarget.ImageView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };

            DescriptorBufferInfo probeBufferInfo = new()
            {
                Buffer = ShBuffer,
                Offset = 0,
                Range = Vk.WholeSize
            };

            DescriptorBufferInfo lightBufferInfo = new()
            {
                Buffer = lightBufferHandle,
                Offset = 0,
                Range = lightBufferSize
            };

            WriteDescriptorSet[] writes = new WriteDescriptorSet[6];

            for (uint i = 0; i < 4; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = DeferredDescriptorSet,
                    DstBinding = i,
                    DstArrayElement = 0,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &imageInfos[i]
                };
            }

            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DeferredDescriptorSet,
                DstBinding = 4,
                DstArrayElement = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &probeBufferInfo
            };

            writes[5] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DeferredDescriptorSet,
                DstBinding = 5,
                DstArrayElement = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &lightBufferInfo
            };

            fixed (WriteDescriptorSet* pWrites = writes)
            {
                Vulkan.Vk.UpdateDescriptorSets(Vulkan.Device, (uint)writes.Length, pWrites, 0, null);
            }
        }
    }

    private void OnFramebufferResize(Vector2D<int> newSize)
    {
        if (newSize.X > 0 && newSize.Y > 0)
        {
            PrimaryTarget.Swapchain.IsSizeDirty = true;
        }
    }

    private void InternalClosing()
    {
        unsafe { Vulkan.Vk.DeviceWaitIdle(Vulkan.Device); }

        OnShutdown();

        unsafe
        {
            if (ShBuffer.Handle != 0) Vulkan.Vk.DestroyBuffer(Vulkan.Device, ShBuffer, null);
            if (ShBufferMemory.Handle != 0) Vulkan.Vk.FreeMemory(Vulkan.Device, ShBufferMemory, null);

            if (GBufferSampler.Handle != 0) Vulkan.Vk.DestroySampler(Vulkan.Device, GBufferSampler, null);
            if (DeferredDescriptorPool.Handle != 0) Vulkan.Vk.DestroyDescriptorPool(Vulkan.Device, DeferredDescriptorPool, null);

            Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, DeferredSet0Layout, null);
            Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, GBufferMaterialSet1Layout, null);
            Vulkan.Vk.DestroyDescriptorSetLayout(Vulkan.Device, EmptySet0Layout, null);
        }

        PrimaryTarget.Swapchain.OnSwapchainResized -= RecreateGBufferTargets;
        Window.FramebufferResize -= OnFramebufferResize;

        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();
        DepthTarget?.Dispose();

        InputContext.Dispose();
        MeshManager.Dispose();
        MaterialManager.Dispose();
        TextureManager.Dispose();
        Core.Dispose();
        Vulkan.Dispose();
    }

    protected virtual void OnStartup() { }
    protected virtual void OnUpdate(float deltaTime) { }
    protected virtual void OnShutdown() { }

    public void Dispose() => Window.Dispose();
}