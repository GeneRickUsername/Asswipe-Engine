using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Client.Pipelines.Shaders;
using Asswipe.Client.Systems.MeshSetup;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Planet;

public sealed partial class PlanetSystem : EntitySystem
{
    [Dependency] private VulkanTextureManager _texture = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;

    private PlanetComputePipeline? _planetPipeline;
    public Dictionary<Entity, float[]> PlanetData = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        _planetPipeline ??= new PlanetComputePipeline();
    }

    public override void Update(float deltaTime)
    {
        // Routine per-frame logic if needed
    }

    [Event]
    public void OnComponentSet(ref ComponentSetEvent ev)
    {
        // 1. Filter strictly for PlanetComponent modifications
        if (ev.ComponentType != typeof(PlanetComponent) || !ev.Entity.Has<PlanetComponent>())
            return;

        Entity entity = ev.Entity;
        if (!Core.World.IsAlive(entity)) return;

        ref var config = ref Core.World.Get<PlanetComponent>(entity);

        if (config.IsGenerated)
            return;

        // 2. Generate Tectonic Hierarchy & Textures
        (TectonicPoint[] plates, PlateCell[] cells) = GenerateTectonicHierarchy(
            config.TectonicPointCount,
            config.PlateCellCount,
            config.Seed
        );

        if (plates.Length == 0 || cells.Length == 0)
        {
            LogError($"Failed to generate tectonic hierarchy for entity #{entity.Id}");
            return;
        }

        var width = config.TextureResolution;
        var height = config.TextureResolution / 2;

        var (rawTex, erodedTex) = _planetPipeline!.ExecutePipeline(
            plates,
            cells,
            config.WaterLevelRatio,
            width,
            height
        );

        config.RawHeightTextureId = _texture.RegisterTexture(rawTex);
        config.ErodedHeightTextureId = _texture.RegisterTexture(erodedTex);
        config.IsGenerated = true;

        PlanetData[entity] = _texture.GetTextureData(config.RawHeightTextureId, width, height);

        _texture.SaveTextureToDisk(config.RawHeightTextureId, $"Planet_{entity.Id}_RawHeight.hdr", width, height);
        _texture.SaveTextureToDisk(config.ErodedHeightTextureId, $"Planet_{entity.Id}_ErodedHeight.hdr", width, height);

        // 3. Assign Material Component safely using helper
        var materialComp = new MaterialComponent
        {
            DescriptorSetPrototype = new ProtoId<DescriptorSetPrototype>("terrainMaterial"),
            ResourcePaths = new List<string>
            {
                $"Planet_{entity.Id}_ErodedHeight.hdr",
                "TerrainInstanceSSBO",
                "GlobalBiomeSSBO",
                MaterialLoadSystem.GroundDetailResource,
                MaterialLoadSystem.GroundNormalHeightResource
            }
        };

        // Commit updated config state back to the Arch world
        if (entity.Has<MaterialComponent>())
            SetComponent(entity, materialComp);
        else
            AddComponent(entity, materialComp);
        SetComponent(entity, config);

        LogInfo($"Planet generation and quadtree parenting completed for entity #{entity.Id}");
    }

    private static (TectonicPoint[] Plates, PlateCell[] Cells) GenerateTectonicHierarchy(int plateCount, int cellCount, int seed)
    {
        var plates = new TectonicPoint[plateCount];
        var cells = new PlateCell[cellCount];

        var rand = new Random(seed);
        float phiRatio = (1.0f + MathF.Sqrt(5.0f)) / 2.0f;

        for (int i = 0; i < plateCount; i++)
        {
            float theta = 2.0f * MathF.PI * rand.NextSingle();
            float y = 1.0f - 2.0f * rand.NextSingle();
            float radius = MathF.Sqrt(MathF.Max(0.0f, 1.0f - y * y));

            Vector3 pos = new(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));
            Vector3 axis = MathF.Abs(pos.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 velDir = Vector3.Cross(pos, axis);
            Vector3 vel = velDir != Vector3.Zero ? Vector3.Normalize(velDir) * rand.NextSingle() * 3.0f : Vector3.Zero;

            plates[i] = new TectonicPoint
            {
                Position = pos,
                Velocity = vel,
                BaseHeight = rand.NextSingle() * 0.6f + 0.2f,
            };
        }

        for (int i = 0; i < cellCount; i++)
        {
            float theta = 2.0f * MathF.PI * i / phiRatio;
            float y = 1.0f - (2.0f * i + 1.0f) / cellCount;
            float radius = MathF.Sqrt(MathF.Max(0.0f, 1.0f - y * y));

            Vector3 cellPos = new(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));

            cells[i] = new PlateCell
            {
                Position = cellPos,
                Velocity = plates[0].Velocity,
                BaseHeight = plates[0].BaseHeight,
                PlateId = 0,
                BoundaryDist = 1.0f
            };
        }

        return (plates, cells);
    }
}