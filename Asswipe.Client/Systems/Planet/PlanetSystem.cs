using System.Numerics;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Client.Pipelines.Shaders;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Systems.Planet;

public sealed class PlanetSystem : EntitySystem
{
    [Dependency] private VulkanTextureManager _texture = default!;
    [Dependency] private GBufferRenderPass _gbuffer = default!;

    private PlanetComputePipeline? _planetPipeline;
    public Dictionary<Entity, float[]> PlanetData = new();

    public override void RegisterSystem()
    {
        _planetPipeline ??= new PlanetComputePipeline();

        World.Observer<PlanetComponent>("OnPlanetConfigured")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref PlanetComponent config) =>
            {
                if (config.IsGenerated) return;

                // 1. Generate Tectonic Hierarchy
                (TectonicPoint[] plates, PlateCell[] cells) = GenerateTectonicHierarchy(
                    config.TectonicPointCount,
                    config.PlateCellCount,
                    config.Seed
                );

                var width = config.TextureResolution;
                var height = config.TextureResolution / 2;

                var (rawTex, erodedTex) = _planetPipeline.ExecutePipeline(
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

                // 2. Populate GlobalBiomeSSBO mapped memory from the Planet's BiomeListPrototype
                if (config.BiomeList.Count > 0)
                {
                    var biomeSsbo = _gbuffer.GlobalBiomeSsbo;
                    unsafe
                    {
                        if (biomeSsbo.MappedPtr != null)
                        {
                            unsafe
                            {
                                GpuBiomeData* mappedBiomes = (GpuBiomeData*)biomeSsbo.MappedPtr;
                                int count = Math.Min(config.BiomeList.Count, 100);

                                for (int i = 0; i < count; i++)
                                {
                                    var b = Proto.Index(config.BiomeList[i]);
                                    mappedBiomes[i] = new GpuBiomeData
                                    {
                                        Color = b.Color,
                                        Precipitation = b.Precipitation,
                                        Temperature = b.Temperature,
                                        Padding = default
                                    };
                                }
                            }
                            LogInfo($"Uploaded {config.BiomeList.Count} biomes to GlobalBiomeSSBO for entity {entity.Id}");
                        }
                    }
                }

                // 3. Assign Material Component with paths mapping to your 3 YAML bindings
                entity.Set(new MaterialComponent
                {
                    DescriptorSetPrototype = new ProtoId<DescriptorSetPrototype>("terrainMaterial"),
                    ResourcePaths = new string[]
                    {
                        $"Planet_{entity.Id}_ErodedHeight.hdr", // Binding 0: CombinedImageSampler
                        "TerrainInstanceSSBO",                   // Binding 1: StorageBuffer
                        "GlobalBiomeSSBO"                        // Binding 2: StorageBuffer
                    }
                });

                entity.Set(config);
                LogInfo($"Planet generation completed for entity {entity.Id} (Seed: {config.Seed})");
            });
    }

    private static (TectonicPoint[] Plates, PlateCell[] Cells) GenerateTectonicHierarchy(int plateCount, int cellCount, int seed)
    {
        var plates = new TectonicPoint[plateCount];
        var cells = new PlateCell[cellCount];

        // SEED INTEGRATION: Pass the seed to Random for deterministic generation
        var rand = new Random(seed);
        float phiRatio = (1.0f + MathF.Sqrt(5.0f)) / 2.0f;

        // 1. Generate Major Tectonic Plate Centers
        for (int i = 0; i < plateCount; i++)
        {
            float theta = 2.0f * MathF.PI * rand.NextSingle();
            float y = 1.0f - 2.0f * rand.NextSingle(); // Uniform distribution across sphere [-1, 1]
            float radius = MathF.Sqrt(MathF.Max(0.0f, 1.0f - y * y));

            Vector3 pos = new(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));

            // Axis-aligned check to prevent zero cross product
            Vector3 axis = MathF.Abs(pos.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 velDir = Vector3.Cross(pos, axis);
            Vector3 vel = velDir != Vector3.Zero ? Vector3.Normalize(velDir) * rand.NextSingle() * 3.0f : Vector3.Zero;

            plates[i] = new TectonicPoint
            {
                Position = pos,
                Velocity = vel,
                BaseHeight = rand.NextSingle() * 0.6f + 0.2f, // Height range [0.2, 0.8]
            };
        }

        // 2. Generate Plate Cells on Golden Spiral
        for (int i = 0; i < cellCount; i++)
        {
            float theta = 2.0f * MathF.PI * i / phiRatio;
            float y = 1.0f - (2.0f * i + 1.0f) / cellCount;
            float radius = MathF.Sqrt(MathF.Max(0.0f, 1.0f - y * y));

            Vector3 cellPos = new(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));

            int bestPlateIdx = 0;
            float minDist1 = float.MaxValue;
            float minDist2 = float.MaxValue;

            var assignedPlate = plates[bestPlateIdx];

            cells[i] = new PlateCell
            {
                Position = cellPos,
                Velocity = assignedPlate.Velocity,
                BaseHeight = assignedPlate.BaseHeight,
                PlateId = bestPlateIdx,
                BoundaryDist = Math.Clamp((minDist2 - minDist1) / 0.2f, 0.0f, 1.0f)
            };
        }

        return (plates, cells);
    }
}