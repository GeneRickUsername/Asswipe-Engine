using System.Numerics;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Pipelines.Shaders;
using Flecs.NET.Core;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetGenerationSystem : EntitySystem
{
    private PlanetComputePipeline? _planetPipeline;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Reuse a single pipeline instance rather than instantiating on every observer invocation
        _planetPipeline ??= new PlanetComputePipeline(
            engine.Vulkan,
            engine.BufferManager,
            engine.TextureManager
        );

        world.Observer<PlanetComponent>("OnPlanetConfigured")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref PlanetComponent config) =>
            {
                // Prevent infinite loop re-entry if already generated
                if (config.IsGenerated) return;

                // 1. Generate Tectonic Point history on CPU using Golden Spiral / Random
                TectonicPoint[] points = GenerateTectonicPoints(config.TectonicPointCount);

                // 2. Dispatch compute execution
                var width = config.TextureResolution;
                var height = config.TextureResolution / 2;

                var (rawTex, erodedTex) = _planetPipeline.ExecutePipeline(
                    points,
                    config.WaterLevelRatio,
                    width,
                    height
                );

                // 3. Update the component values
                config.RawHeightTextureId = engine.TextureManager.RegisterTexture(rawTex);
                config.ErodedHeightTextureId = engine.TextureManager.RegisterTexture(erodedTex);
                config.IsGenerated = true;

                //engine.TextureManager.SaveTextureToDisk(config.RawHeightTextureId, $"Planet_{entity.Id}_RawHeight.png", width, height);
                //engine.TextureManager.SaveTextureToDisk(config.ErodedHeightTextureId, $"Planet_{entity.Id}_ErodedHeight.png", width, height);
                // 4. CRITICAL: Commit mutations back to Flecs entity storage
                entity.Set(config);
                LogInfo($"Planet generation completed for entity {entity.Id}. RawHeightTextureId: {config.RawHeightTextureId}, ErodedHeightTextureId: {config.ErodedHeightTextureId}");
            });
    }

    private static TectonicPoint[] GenerateTectonicPoints(int count)
    {
        var points = new TectonicPoint[count];
        var rand = new Random();
        float phiRatio = (1.0f + MathF.Sqrt(5.0f)) / 2.0f; // Golden Ratio

        for (int i = 0; i < count; i++)
        {
            // Golden spiral distribution across unit sphere
            float theta = 2.0f * MathF.PI * i / phiRatio;
            float y = 1.0f - (2.0f * i + 1.0f) / count;
            float radius = MathF.Sqrt(1.0f - y * y);

            Vector3 pos = new(radius * MathF.Cos(theta), y, radius * MathF.Sin(theta));
            Vector3 vel = Vector3.Normalize(Vector3.Cross(pos, Vector3.UnitY)) * (float)rand.NextDouble();

            points[i] = new TectonicPoint
            {
                Position = pos,
                Velocity = vel,
                BaseHeight = (float)rand.NextDouble() * 0.1f,
                CrustType = rand.NextDouble() > 0.4 ? 1.0f : 0.0f // ~60% Continental, 40% Oceanic
            };
        }

        return points;
    }
}