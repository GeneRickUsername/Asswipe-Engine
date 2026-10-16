using System.Numerics;
using Asswipe.Client.Components.Context;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Pipelines;

namespace Asswipe.Systems;

public sealed partial class LightGatherSystem : EntitySystem
{
    [Dependency] private VulkanBufferManager _buffer = default!;

    private Query<TransformComponent, LightProbeComponent> _probeQuery = default!;
    private Query<TransformComponent, LightComponent> _lightQuery = default!;

    public override void RegisterSystem()
    {
        // Cache queries once during registration for performance
        _probeQuery = World.Query<TransformComponent, LightProbeComponent>();
        _lightQuery = World.Query<TransformComponent, LightComponent>();

        World.System("LightGatherSystem")
            .Kind<RenderPipeline>()
            .Run((Iter it) =>
            {
                if (!World.Has<RenderFrameContextComponent>()) return;

                unsafe
                {
                    // =========================================================================
                    // 1. GATHER LIGHT PROBES
                    // =========================================================================
                    _probeQuery.Each((entity, ref transform, ref probe) =>
                    {
                        ref var frameCtx = ref World.GetMut<RenderFrameContextComponent>();
                        ref var lightCtx = ref frameCtx.LightBufferContext;

                        if (lightCtx.HostProbesPtr == null || lightCtx.ActiveProbeCount >= lightCtx.MaxProbes)
                            return;

                        Vector3 worldPos = transform.WorldMatrix.GetTranslation().ToFloat();

                        ref GpuLightProbeData dst = ref *(lightCtx.HostProbesPtr + lightCtx.ActiveProbeCount);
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
                    });

                    // =========================================================================
                    // 2. GATHER GPU LIGHTS
                    // =========================================================================
                    _lightQuery.Each((entity, ref transform, ref lightComp) =>
                    {
                        ref var frameCtx = ref World.GetMut<RenderFrameContextComponent>();
                        ref var lightCtx = ref frameCtx.LightBufferContext;

                        if (lightCtx.HostLightsPtr == null || lightCtx.ActiveLightCount >= lightCtx.MaxLights)
                            return;

                        Vector3 worldPos = transform.WorldMatrix.GetTranslation().ToFloat();
                        Vector3 worldDir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix.ToFloat()));

                        Matrix4x4 lightView = Matrix4x4.CreateLookAt(worldPos, worldPos + worldDir, Vector3.UnitY);
                        Matrix4x4 lightProj = Matrix4x4.Identity;

                        if (lightComp.LightType == LightType.Spot)
                        {
                            float fov = lightComp.OuterConeAngle * 2.0f;
                            lightProj = Matrix4x4.CreatePerspectiveFieldOfView(fov, 1.0f, 0.1f, lightComp.Range);
                        }
                        else if (lightComp.LightType == LightType.Directional)
                        {
                            float orthoSize = 20.0f;
                            lightProj = Matrix4x4.CreateOrthographic(orthoSize, orthoSize, 0.1f, lightComp.Range);
                        }

                        ref GpuLightData dst = ref *(lightCtx.HostLightsPtr + lightCtx.ActiveLightCount);
                        dst.PositionWS = new Vector4(worldPos, (float)lightComp.LightType);
                        dst.Color = new Vector4(lightComp.Color, lightComp.Intensity);
                        dst.DirectionWS = new Vector4(worldDir, lightComp.Range);
                        dst.LightViewProj = lightView * lightProj;
                        dst.SpotParams = new Vector4(MathF.Cos(lightComp.InnerConeAngle), MathF.Cos(lightComp.OuterConeAngle), 0.005f, lightComp.ShadowIndex);

                        lightCtx.ActiveLightCount++;
                    });
                }

                // =========================================================================
                // 3. UPDATE GPU BUFFER COUNTS
                // =========================================================================
                ref var finalCtx = ref World.GetMut<RenderFrameContextComponent>();
                _buffer.UpdateCounts(finalCtx.LightBufferContext.ActiveProbeCount, finalCtx.LightBufferContext.ActiveLightCount);
            });
    }
}
