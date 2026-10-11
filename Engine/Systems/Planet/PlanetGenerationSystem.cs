using System.Numerics;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Pipelines.Shaders;
using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;
using Flecs.NET.Core;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetGenerationSystem : EntitySystem
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanTextureManager _texture = default!;

    private PlanetComputePipeline? _planetPipeline;
    public Dictionary<Entity, float[]> PlanetData = new();

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Reuse a single pipeline instance rather than instantiating on every observer invocation
        _planetPipeline ??= new PlanetComputePipeline(
            _vulkan,
            _buffer,
            _texture
        );

        world.Observer<PlanetComponent>("OnPlanetConfigured")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref PlanetComponent config) =>
            {
                // Prevent infinite loop re-entry if already generated
                if (config.IsGenerated) return;

                // 1. Generate Tectonic Point history on CPU using Golden Spiral / Random
                (TectonicPoint[] plates, PlateCell[] cells) = GenerateTectonicHierarchy(config.TectonicPointCount, config.TectonicPointCount);

                // 2. Dispatch compute execution
                var width = config.TextureResolution;
                var height = config.TextureResolution / 2;

                var (rawTex, erodedTex) = _planetPipeline.ExecutePipeline(
                    plates,
                    cells,
                    config.WaterLevelRatio,
                    width,
                    height
                );

                // 3. Update the component values
                config.RawHeightTextureId = _texture.RegisterTexture(rawTex);
                config.ErodedHeightTextureId = _texture.RegisterTexture(erodedTex);
                config.IsGenerated = true;

                PlanetData[entity] = _texture.GetTextureData(config.RawHeightTextureId, width, height);
                _texture.SaveTextureToDisk(config.RawHeightTextureId, $"Planet_{entity.Id}_RawHeight.hdr", width, height);
                _texture.SaveTextureToDisk(config.ErodedHeightTextureId, $"Planet_{entity.Id}_ErodedHeight.hdr", width, height);

                entity.Set(new MaterialComponent
                {
                    DescriptorSetPrototype = new ProtoId<DescriptorSetPrototype>("terrainMaterial"),
                    ResourcePaths = new string[]
                    { 
                        $"Planet_{entity.Id}_ErodedHeight.hdr",
                        "TerrainInstanceSSBO"
                    }
                });

                entity.Set(config);
                LogInfo($"Planet generation completed for entity {entity.Id}. RawHeightTextureId: {config.RawHeightTextureId}, ErodedHeightTextureId: {config.ErodedHeightTextureId}");
            });
    }

    private static (TectonicPoint[] Plates, PlateCell[] Cells) GenerateTectonicHierarchy(int plateCount, int cellCount = 1000)
    {
        var plates = new TectonicPoint[plateCount];
        var cells = new PlateCell[cellCount];
        var rand = new Random();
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