using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Buffer;

namespace Asswipe.Engine.Systems;

public sealed partial class LightGatherSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // =========================================================================
        // 1. LIGHT PROBE SYSTEM
        // =========================================================================
        world.System<TransformComponent, LightProbeComponent>("GatherLightProbesSystem")
            .Kind(Ecs.OnStore)
            .Each((Entity entity, ref TransformComponent transform, ref LightProbeComponent probe) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                unsafe
                {
                    if (lightCtx.HostProbesPtr == null || lightCtx.ActiveProbeCount >= lightCtx.MaxProbes)
                        return;

                    // Extract exact World Position from WorldMatrix (Translation column/row offset)
                    Vector3 worldPos = transform.WorldMatrix.Translation;

                    // Write probe into mapped memory
                    GpuLightProbeData gpuProbe = new()
                    {
                        Position = new Vector4(worldPos, 1.0f),
                        L0_0 = probe.L0_0,
                        L1_m1 = probe.L1_m1,
                        L1_0 = probe.L1_0,
                        L1_p1 = probe.L1_p1,
                        L2_m2 = probe.L2_m2,
                        L2_m1 = probe.L2_m1,
                        L2_0 = probe.L2_0,
                        L2_p1 = probe.L2_p1,
                        L2_p2 = probe.L2_p2,
                    };
                    
                    lightCtx.HostProbesPtr[lightCtx.ActiveProbeCount] = gpuProbe;
                    lightCtx.ActiveProbeCount++;
                }
            });

        // =========================================================================
        // 2. GPU LIGHT DATA SYSTEM
        // =========================================================================
        world.System<TransformComponent, LightComponent>("GatherGpuLightsSystem")
            .Kind(Ecs.OnStore)
            .Each((Entity entity, ref TransformComponent transform, ref LightComponent lightComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                unsafe
                {
                    if (lightCtx.HostLightsPtr == null || lightCtx.ActiveLightCount >= lightCtx.MaxLights)
                        return;

                    // Calculate world position & forward direction vector from WorldMatrix
                    Vector3 worldPos = transform.WorldMatrix.Translation;
                    Vector3 worldDir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix));

                    GpuLightData gpuLight = new()
                    {
                        PositionWS = new Vector4(worldPos, lightComp.Range),
                        Color = new Vector4(lightComp.Color * lightComp.Intensity, (float)lightComp.Type),
                        DirectionWS = new Vector4(worldDir, MathF.Cos(lightComp.InnerConeAngle)),
                        SpotParams = new Vector4(MathF.Cos(lightComp.OuterConeAngle), lightComp.ShadowIndex, 0f, 0f)
                    };

                    lightCtx.HostLightsPtr[lightCtx.ActiveLightCount] = gpuLight;
                    lightCtx.ActiveLightCount++;
                }
            });
    }
}