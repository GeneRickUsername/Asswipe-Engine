using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Pipelines;

namespace Asswipe.Engine.Systems;

public sealed partial class LightGatherSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // =========================================================================
        // 1. LIGHT PROBE SYSTEM
        // =========================================================================
        world.System<TransformComponent, LightProbeComponent>("GatherLightProbesSystem")
            .Kind<RenderPipeline>()
            .Each((Entity entity, ref TransformComponent transform, ref LightProbeComponent probe) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                unsafe
                {
                    if (lightCtx.HostProbesPtr == null || lightCtx.ActiveProbeCount >= lightCtx.MaxProbes)
                        return;

                    Vector3 worldPos = transform.WorldMatrix.GetTranslation().ToFloat();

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
            .Kind<RenderPipeline>()
            .Each((Entity entity, ref TransformComponent transform, ref LightComponent lightComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                unsafe
                {
                    if (lightCtx.HostLightsPtr == null || lightCtx.ActiveLightCount >= lightCtx.MaxLights)
                        return;

                    Vector3 worldPos = transform.WorldMatrix.GetTranslation().ToFloat();
                    Vector3 worldDir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix.ToFloat()));


                    Matrix4x4 lightView = Matrix4x4.CreateLookAt(worldPos, worldPos + worldDir, Vector3.UnitY);
                    Matrix4x4 lightProj = Matrix4x4.Identity;

                    if (lightComp.LightType == LightType.Spot)
                    {
                        // Spot lights use perspective projection based on outer cone angle
                        float fov = lightComp.OuterConeAngle * 2.0f;
                        lightProj = Matrix4x4.CreatePerspectiveFieldOfView(fov, 1.0f, 0.1f, lightComp.Range);
                    }
                    else if (lightComp.LightType == LightType.Directional)
                    {
                        // Directional lights use orthographic projection
                        float orthoSize = 20.0f; // Adjust based on scene scale / shadow map coverage
                        lightProj = Matrix4x4.CreateOrthographic(orthoSize, orthoSize, 0.1f, lightComp.Range);
                    }

                    // Direct reference to destination in mapped memory
                    ref GpuLightData dst = ref *(lightCtx.HostLightsPtr + lightCtx.ActiveLightCount);
                    dst.PositionWS = new Vector4(worldPos, (float)lightComp.LightType);
                    dst.Color = new Vector4(lightComp.Color, lightComp.Intensity);
                    dst.DirectionWS = new Vector4(worldDir, lightComp.Range);
                    dst.LightViewProj = lightView * lightProj;
                    dst.SpotParams = new Vector4(MathF.Cos(lightComp.InnerConeAngle), MathF.Cos(lightComp.OuterConeAngle), 0.005f, lightComp.ShadowIndex);

                    lightCtx.ActiveLightCount++;
                }
            });
    }
}