using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes;
using Silk.NET.Vulkan;
using Dependency = Asswipe.Engine.DependencyAttribute;

namespace Asswipe.Client.Managers;

public class VulkanMaterialManager : ResourceManager<MaterialKey, VulkanMaterialAsset>
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanTextureManager _texture = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private DescriptorPool _descriptorPool => _vulkan.DescriptorPool;
    private DescriptorSetLayout _materialLayout;
    private DescriptorSetLayout _boneLayout;

    private uint _defaultAlbedoId;
    private uint _defaultNormalId;
    private uint _defaultDitherId;

    // Buffer objects backing the dummy bone SSBO
    private VulkanBuffer _dummyBoneBuffer;

    /// <summary>
    /// Fallback descriptor set used when an entity does not specify a material asset.
    /// </summary>
    public DescriptorSet DefaultMaterialDescriptorSet { get; private set; }

    /// <summary>
    /// Fallback descriptor set for Set 1 (Bone SSBO) used for unskinned meshes.
    /// </summary>
    public DescriptorSet DefaultBoneDescriptorSet { get; private set; }

    /// <summary>File names (without .png) of the detail layers in Assets/Textures/Materials, in <see cref="SurfaceMaterial"/> order.</summary>
    public static readonly string[] SurfaceMaterialNames = { "flesh", "metal", "leather", "wood", "plastic", "glass", "plaster", "stone", "mud", "cloth", "mail" };

    /// <summary>File names of the effect mask layers in Assets/Textures/Materials (layer 0 = dirt, 1 = damage).</summary>
    public static readonly string[] EffectMaskNames = { "effect_dirt", "effect_damage" };

    public const string SurfaceTextureFolder = "Assets/Textures/Materials";

    /// <summary>G-buffer set 2: material slot SSBO + detail array + effect mask array. Bound once for every batch.</summary>
    public DescriptorSet SurfaceMaterialDescriptorSet { get; private set; }

    /// <summary>Texture ids (in <see cref="VulkanTextureManager"/>) of the surface detail and effect arrays.</summary>
    public uint SurfaceDetailArrayId { get; private set; }
    public uint EffectMaskArrayId { get; private set; }

    /// <summary>Texture ids of the planet ground arrays (one layer per <see cref="GroundLayer"/>), 0 until first used.</summary>
    public uint GroundDetailArrayId { get; private set; }
    public uint GroundNormalHeightArrayId { get; private set; }

    private readonly Dictionary<TrimSheetKind, DescriptorSet> _trimSets = new();

    public VulkanMaterialManager() { }

    /// <summary>
    /// Builds the ground texture arrays the terrain samples, once, when the first planet needs them (so maps without
    /// a planet pay nothing). See <see cref="GroundTextureGenerator"/>.
    /// </summary>
    public void EnsureGroundTextures()
    {
        if (GroundDetailArrayId != 0) return;

        GroundLayer[] layers = Enum.GetValues<GroundLayer>();
        var detail = new byte[layers.Length][];
        var normalHeight = new byte[layers.Length][];
        Parallel.For(0, layers.Length, i => (detail[i], normalHeight[i]) = GroundTextureGenerator.Build(layers[i]));

        uint size = GroundTextureGenerator.Size;
        GroundDetailArrayId = _texture.CreateTextureArray(detail, size, size, Format.R8G8B8A8Unorm, mipmaps: true);
        GroundNormalHeightArrayId = _texture.CreateTextureArray(normalHeight, size, size, Format.R8G8B8A8Unorm, mipmaps: true);
    }

    /// <summary>
    /// Builds and caches a Set-0 <see cref="DescriptorSet"/> for an X-seamless mega-material trim sheet
    /// (<see cref="TrimSheetGenerator"/>): binding 0 carries the pixel-exact material mask (R = stone/tile/plank ID,
    /// G = chipped edge wear, B = solid-vs-crevice mask, A = micro-roughness), binding 1 carries tangent-space
    /// Normal + SPOM Heightmap. Zero baked albedo colors — all palette colors come from <see cref="MaterialSlot"/>!
    /// </summary>
    public unsafe DescriptorSet GetOrCreateTrimMaterial(TrimSheetKind kind)
    {
        if (_trimSets.TryGetValue(kind, out var existing) && existing.Handle != 0)
            return existing;

        var (maskBytes, normalHeightBytes) = TrimSheetGenerator.Build(kind);
        uint size = TrimSheetGenerator.Size;
        uint maskId = _texture.CreateTexture2D(maskBytes, size, size, Format.R8G8B8A8Unorm, mipmaps: true,
            SamplerAddressMode.Repeat, SamplerAddressMode.ClampToEdge);
        uint normalId = _texture.CreateTexture2D(normalHeightBytes, size, size, Format.R8G8B8A8Unorm, mipmaps: true,
            SamplerAddressMode.Repeat, SamplerAddressMode.ClampToEdge);

        var albedoTex = _texture.GetTexture(maskId)!;
        var normalTex = _texture.GetTexture(normalId)!;
        var ditherTex = _texture.Get(_defaultDitherId)!;

        DescriptorSetLayout layout = _materialLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };
        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet set);

        DescriptorImageInfo* images = stackalloc DescriptorImageInfo[3];
        images[0] = new DescriptorImageInfo { ImageView = albedoTex.ImageView, Sampler = albedoTex.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[1] = new DescriptorImageInfo { ImageView = normalTex.ImageView, Sampler = normalTex.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[2] = new DescriptorImageInfo { ImageView = ditherTex.ImageView, Sampler = ditherTex.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];
        for (uint i = 0; i < 3; i++)
        {
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = i,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &images[i]
            };
        }
        _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);
        _trimSets[kind] = set;
        return set;
    }

    /// <summary>
    /// Builds the surface material texture arrays and the set-2 descriptor that points at them and at the per-instance
    /// material slot SSBO. A layer whose PNG is missing (or the wrong size) is generated procedurally instead.
    /// </summary>
    public unsafe void InitializeSurfaceMaterials(DescriptorSetLayout surfaceLayout, VulkanBuffer materialSlotSsbo,
        ImageView bodyDamage, Sampler bodyDamageSampler)
    {
        SurfaceDetailArrayId = BuildLayeredArray(SurfaceMaterialNames, i => SurfaceTextureGenerator.Detail((SurfaceMaterial)i));
        EffectMaskArrayId = BuildLayeredArray(EffectMaskNames, i => i == 0 ? SurfaceTextureGenerator.DirtMask() : SurfaceTextureGenerator.DamageMask());

        VulkanTextureAsset detail = _texture.GetTexture(SurfaceDetailArrayId)!;
        VulkanTextureAsset effects = _texture.GetTexture(EffectMaskArrayId)!;

        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &surfaceLayout
        };
        if (_vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet set) != Result.Success)
            throw new Exception("[VulkanMaterialManager] Failed to allocate the surface material descriptor set.");
        SurfaceMaterialDescriptorSet = set;

        DescriptorBufferInfo slotInfo = new() { Buffer = materialSlotSsbo.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorImageInfo* images = stackalloc DescriptorImageInfo[3];
        images[0] = new DescriptorImageInfo { ImageView = detail.ImageView, Sampler = detail.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[1] = new DescriptorImageInfo { ImageView = effects.ImageView, Sampler = effects.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        // The damage texture array stays in GENERAL: compute adds the running blood to it in place.
        images[2] = new DescriptorImageInfo { ImageView = bodyDamage, Sampler = bodyDamageSampler, ImageLayout = ImageLayout.General };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[4];
        writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &slotInfo };
        writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &images[0] };
        writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &images[1] };
        writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &images[2] };
        _vk.UpdateDescriptorSets(_device, 4, writes, 0, null);
    }

    /// <summary>
    /// One RGBA8 (UNORM: these are masks, not colours) array layer per name: the PNG at
    /// <see cref="SurfaceTextureFolder"/>/&lt;name&gt;.png when it exists and matches the first layer's size, else the
    /// procedural fallback.
    /// </summary>
    private uint BuildLayeredArray(string[] names, Func<int, byte[]> fallback)
    {
        var layers = new byte[names.Length][];
        uint width = 0, height = 0;

        for (int i = 0; i < names.Length; i++)
        {
            string path = Path.Combine(SurfaceTextureFolder, names[i] + ".png");
            if (!File.Exists(path)) continue;
            try
            {
                using var stream = File.OpenRead(path);
                var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                if (width == 0) { width = (uint)image.Width; height = (uint)image.Height; }
                if (image.Width != width || image.Height != height)
                {
                    LogWarning($"'{path}' is {image.Width}x{image.Height}; the other layers are {width}x{height}. Using the procedural layer.");
                    continue;
                }
                layers[i] = image.Data;
            }
            catch (Exception ex)
            {
                LogWarning($"Could not read '{path}' ({ex.Message}). Using the procedural layer.");
            }
        }

        if (width == 0) { width = height = SurfaceTextureGenerator.Size; }
        for (int i = 0; i < names.Length; i++)
        {
            if (layers[i] != null) continue;
            layers[i] = (int)width == SurfaceTextureGenerator.Size && (int)height == SurfaceTextureGenerator.Size
                ? fallback(i)
                : Resize(fallback(i), SurfaceTextureGenerator.Size, (int)width, (int)height);
        }

        return _texture.CreateTextureArray(layers, width, height, Format.R8G8B8A8Unorm);
    }

    /// <summary>Nearest-neighbour resize of a square RGBA8 image (only so a procedural layer can sit beside authored ones).</summary>
    private static byte[] Resize(byte[] src, int srcSize, int width, int height)
    {
        var dst = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sx = x * srcSize / width, sy = y * srcSize / height;
                System.Buffer.BlockCopy(src, (sy * srcSize + sx) * 4, dst, (y * width + x) * 4, 4);
            }
        return dst;
    }

    public unsafe void Initialize(DescriptorSetLayout materialLayout, DescriptorSetLayout boneLayout)
    {
        _materialLayout = materialLayout;
        _boneLayout = boneLayout;

        // Clean 1x1 lossless fallback textures (exact white + exact flat tangent normal (0,0,1), zero JPEG skew
        // and textureSize == 1 so non-trim entities never masquerade as 2K trim sheets).
        _defaultAlbedoId = _texture.CreateTexture2D([255, 255, 255, 255], 1, 1, Format.R8G8B8A8Unorm, mipmaps: false);
        _defaultNormalId = _texture.CreateTexture2D([128, 128, 255, 255], 1, 1, Format.R8G8B8A8Unorm, mipmaps: false);
        _defaultDitherId = _texture.GetOrLoad("Assets/Textures/bayer_8x8.jpg");

        // Create the default fallback material asset & expose its descriptor set
        VulkanMaterialAsset defaultMaterial = LoadAsset(new MaterialKey(string.Empty, string.Empty));
        DefaultMaterialDescriptorSet = defaultMaterial.MaterialDescriptorSet;

        uint bufferSize = (uint)sizeof(Matrix4x4);

        // 1. Create Host-Coherent SSBO Buffer
        _dummyBoneBuffer = _buffer.CreateBuffer(
            bufferSize,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        // 2. Write Identity Matrix to the buffer
        // Check if your VulkanBuffer struct exposes a pre-mapped pointer (e.g., MappedPointer)
        void* mappedPtr = _dummyBoneBuffer.MappedPtr;

        if (mappedPtr == null)
        {
            _vk.MapMemory(_device, _dummyBoneBuffer.Memory, 0, bufferSize, 0, &mappedPtr);
            Matrix4x4 identity = Matrix4x4.Identity;
            Unsafe.CopyBlock(mappedPtr, &identity, bufferSize);
            _vk.UnmapMemory(_device, _dummyBoneBuffer.Memory);
        }
        else
        {
            Matrix4x4 identity = Matrix4x4.Identity;
            Unsafe.CopyBlock(mappedPtr, &identity, bufferSize);
        }

        // 3. Allocate Set 1 Descriptor Set
        DescriptorSetLayout layout = _boneLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet dummySet);
        DefaultBoneDescriptorSet = dummySet;

        // 4. Bind the buffer to Descriptor Set 1 (Binding 0)
        DescriptorBufferInfo bufferInfo = new()
        {
            Buffer = _dummyBoneBuffer.Handle,
            Offset = 0,
            Range = bufferSize
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DefaultBoneDescriptorSet,
            DstBinding = 0,
            DstArrayElement = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    protected override unsafe VulkanMaterialAsset LoadAsset(MaterialKey key)
    {
        // 1. Get/Load underlying GPU textures
        uint albedoId = string.IsNullOrEmpty(key.AlbedoPath)
            ? _defaultAlbedoId
            : _texture.GetOrLoad(key.AlbedoPath);

        uint normalId = string.IsNullOrEmpty(key.NormalPath)
            ? _defaultNormalId
            : _texture.GetOrLoad(key.NormalPath);
        uint ditherId = _defaultDitherId;

        VulkanTextureAsset albedoTex = _texture.GetTexture(albedoId)!;
        VulkanTextureAsset normalTex = _texture.GetTexture(normalId)!;
        VulkanTextureAsset ditherTex = _texture.GetTexture(ditherId)!;

        // 2. Allocate Set 0 Descriptor Set
        DescriptorSetLayout layout = _materialLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet descriptorSet);

        // 3. Write Texture Info safely using contiguous stack memory via stackalloc
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[3];

        imageInfos[0] = new DescriptorImageInfo
        {
            ImageView = albedoTex.ImageView,
            Sampler = albedoTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        imageInfos[1] = new DescriptorImageInfo
        {
            ImageView = normalTex.ImageView,
            Sampler = normalTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        imageInfos[2] = new DescriptorImageInfo
        {
            ImageView = ditherTex.ImageView,
            Sampler = ditherTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];

        // Binding 0: Albedo Texture
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[0]
        };

        // Binding 1: Normal Map Texture
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[1]
        };

        // Binding 2: Bayer Dither Texture
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[2]
        };

        _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);

        return new VulkanMaterialAsset(_vk, _device, _descriptorPool, descriptorSet, albedoId, normalId);
    }
}

