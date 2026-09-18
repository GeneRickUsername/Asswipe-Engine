using System.Numerics;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Pipelines.Shaders;

namespace Asswipe.Engine.Systems.Planet;

public sealed class PlanetGenerationSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        var ctx = world.Get<EngineContext>();

        // Triggers instantly when PlanetComponent is added or updated on an entity
        world.Observer<PlanetComponent>("OnPlanetConfigured")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref PlanetComponent config) =>
            {
                // 1. Generate Tectonic Point history on CPU using Golden Spiral / Random
                TectonicPoint[] points = GenerateTectonicPoints(config.TectonicPointCount);

                // 2. Instantiate compute pipeline using context dependencies & dispatch execution
                int width = config.TextureResolution;
                int height = config.TextureResolution / 2;

                //var planetPipeline = new PlanetComputePipeline(ctx.Engine.Vulkan, ctx.Engine.BufferManager, ctx.Engine.TextureManager);

                //var (rawTex, erodedTex) = planetPipeline.ExecutePipeline(points, config.WaterLevelRatio, (uint)width, (uint)height);

                // 3. Attach output textures to the Planet Entity
                //config.RawHeightTextureHandle = rawTex;
                //config.ErodedHeightTextureHandle = erodedTex;
                config.IsGenerated = true;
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