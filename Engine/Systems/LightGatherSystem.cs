using System;
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Graphics.Buffers;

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

                    Vector3 worldPos = transform.WorldMatrix.Translation;

                    // Obtain a managed reference directly to the host-mapped GPU buffer memory location
                    ref GpuLightProbeData dst = ref *(lightCtx.HostProbesPtr + lightCtx.ActiveProbeCount);

                    // Assign fields directly into mapped memory
                    dst.Position = new Vector4(worldPos, 1.0f);
                    dst.L0_0 = probe.L0_0;
                    dst.L1_m1 = probe.L1_m1;
                    dst.L1_0 = probe.L1_0;
                    dst.L1_p1 = probe.L1_p1;
                    dst.L2_m2 = probe.L2_m2;
                    dst.L2_m1 = probe.L2_m1;
                    dst.L2_0 = probe.L2_0;
                    dst.L2_p1 = probe.L2_p1;
                    dst.L2_p2 = probe.L2_p2;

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

                    Vector3 worldPos = transform.WorldMatrix.Translation;
                    Vector3 worldDir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix));

                    // Direct reference to destination in mapped memory
                    ref GpuLightData dst = ref *(lightCtx.HostLightsPtr + lightCtx.ActiveLightCount);

                    dst.PositionWS = new Vector4(worldPos, lightComp.Range);
                    dst.Color = new Vector4(lightComp.Color * lightComp.Intensity, (float)lightComp.LightType);
                    dst.DirectionWS = new Vector4(worldDir, MathF.Cos(lightComp.InnerConeAngle));
                    dst.SpotParams = new Vector4(MathF.Cos(lightComp.OuterConeAngle), lightComp.ShadowIndex, 0f, 0f);

                    lightCtx.ActiveLightCount++;
                }
            });
    }
}