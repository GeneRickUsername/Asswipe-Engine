using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Systems;

public sealed partial class RadianceCascadeSystem : EntitySystem
{
    private const int DEFAULT_SAMPLE_COUNT = 64;
    private const float GOLDEN_RATIO = 1.61803398875f;
    private static readonly Vector3 SKY_RADIANCE = new Vector3(0.2f, 0.45f, 0.8f) * 0.5f;

    private struct CachedLight
    {
        public Vector3 Position;
        public Vector3 Color;
        public Vector3 Forward;
        public float Range;
        public float Intensity;
        public float InnerConeAngle;
        public float OuterConeAngle;
        public LightType LightType;
    }

    private static readonly CachedLight[] LightCache = new CachedLight[256];
    private static int _cachedLightCount = 0;

    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // =========================================================================
        // 1. RADIANCE CASCADE GATHER SYSTEM (Zero Allocations via .Iter)
        // =========================================================================
        world.System<TransformComponent, LightProbeComponent, RadianceProbeGatherComponent>("CascadeSystem")
            .Kind(Ecs.OnUpdate)
            .Iter((Iter it, Span<TransformComponent> transforms, Span<LightProbeComponent> probes, Span<RadianceProbeGatherComponent> gathers) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                // Pre-cache scene lights ONCE per system iteration batch rather than per-probe
                _cachedLightCount = 0;
                world.Query<TransformComponent, LightComponent>().Iter((Iter lightIt, Span<TransformComponent> lightTransforms, Span<LightComponent> lights) =>
                {
                    for (int i = 0; i < lightIt.Count(); i++)
                    {
                        if (_cachedLightCount >= LightCache.Length) break;

                        ref var cached = ref LightCache[_cachedLightCount++];
                        ref readonly var lightTransform = ref lightTransforms[i];
                        ref readonly var light = ref lights[i];

                        cached.Position = lightTransform.WorldMatrix.GetTranslation().ToFloat();
                        cached.Color = light.Color;
                        cached.Intensity = light.Intensity;
                        cached.Range = light.Range;
                        cached.LightType = light.LightType;
                        cached.InnerConeAngle = light.InnerConeAngle;
                        cached.OuterConeAngle = light.OuterConeAngle;
                        cached.Forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, lightTransform.WorldMatrix.ToFloat()));
                    }
                });

                // Iterate all probe components directly via Spans
                for (int p = 0; p < it.Count(); p++)
                {
                    ref readonly var transform = ref transforms[p];
                    ref var gatherComp = ref gathers[p];

                    Vector3 probePos = transform.WorldMatrix.GetTranslation().ToFloat();
                    int sampleLength = gatherComp.Samples.Length;

                    for (int i = 0; i < sampleLength; i++)
                    {
                        float theta = 2.0f * MathF.PI * i / GOLDEN_RATIO;
                        float cosPhi = Math.Clamp(1.0f - 2.0f * (i + 0.5f) / sampleLength, -1.0f, 1.0f);
                        float phi = MathF.Acos(cosPhi);

                        float sinPhi = MathF.Sin(phi);
                        Vector3 rayDir = new Vector3(
                            MathF.Cos(theta) * sinPhi,
                            MathF.Sin(theta) * sinPhi,
                            cosPhi // MathF.Cos(Acos(cosPhi)) simplifies directly to cosPhi
                        );

                        Vector3 accumulatedRadiance = GatherRayRadianceCached(probePos, rayDir, _cachedLightCount);

                        gatherComp.Samples[i] = new RadianceSample
                        {
                            Direction = rayDir,
                            Radiance = accumulatedRadiance
                        };
                    }
                }
            });

        // =========================================================================
        // 2. SPHERICAL HARMONICS ENCODING & GPU STREAMING (Zero Allocations via .Iter)
        // =========================================================================
        world.System<TransformComponent, LightProbeComponent, RadianceProbeGatherComponent, CascadeProbeTagComponent>("SphericalHarmonicsEncodingSystem")
            .Kind(Ecs.OnStore)
            .Iter((Iter it, Span<TransformComponent> transforms, Span<LightProbeComponent> probes, Span<RadianceProbeGatherComponent> gathers, Span<CascadeProbeTagComponent> tags) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                frameCtx.DeferredLightingPushConstants.CascadeGridParams0 = new Vector4(2.0f, 8.0f, 0.0f, 0.0f);
                frameCtx.DeferredLightingPushConstants.CascadeGridParams1 = new Vector4(8.0f, 8.0f, 0.0f, 0.0f);
                frameCtx.DeferredLightingPushConstants.CascadeGridParams2 = new Vector4(32.0f, 8.0f, 0.0f, 0.0f);

                unsafe
                {
                    if (lightCtx.HostProbesPtr == null) return;

                    int dim = 8;
                    int gridVolume = dim * dim * dim;

                    Span<Vector3> shCoefficients = stackalloc Vector3[9];
                    Span<float> Y = stackalloc float[9];

                    for (int p = 0; p < it.Count(); p++)
                    {
                        ref readonly var transform = ref transforms[p];
                        ref var probe = ref probes[p];
                        ref readonly var gatherComp = ref gathers[p];
                        ref readonly var tag = ref tags[p];

                        int flatProbeIdx = (int)((tag.CascadeIndex * gridVolume) + (tag.GridIndex.Z * dim * dim + tag.GridIndex.Y * dim + tag.GridIndex.X));

                        if (flatProbeIdx >= lightCtx.MaxProbes) continue;

                        shCoefficients.Clear();

                        int sampleCount = gatherComp.Samples.Length;
                        float weight = (4.0f * MathF.PI) / sampleCount;

                        for (int i = 0; i < sampleCount; i++)
                        {
                            ref readonly var sample = ref gatherComp.Samples[i];
                            EvaluateL2Basis(sample.Direction, Y);

                            for (int j = 0; j < 9; j++)
                            {
                                shCoefficients[j] += sample.Radiance * Y[j] * weight;
                            }
                        }

                        // Update local components
                        probe.L0_0 = new Vector4(shCoefficients[0], 0f);
                        probe.L1_m1 = new Vector4(shCoefficients[1], 0f);
                        probe.L1_0 = new Vector4(shCoefficients[2], 0f);
                        probe.L1_p1 = new Vector4(shCoefficients[3], 0f);
                        probe.L2_m2 = new Vector4(shCoefficients[4], 0f);
                        probe.L2_m1 = new Vector4(shCoefficients[5], 0f);
                        probe.L2_0 = new Vector4(shCoefficients[6], 0f);
                        probe.L2_p1 = new Vector4(shCoefficients[7], 0f);
                        probe.L2_p2 = new Vector4(shCoefficients[8], 0f);

                    }
                }
            });
    }

    /// <summary>
    /// Calculates incoming incident radiance along a direction ray by evaluating active lights and environment.
    /// </summary>
    private static Vector3 GatherRayRadianceCached(Vector3 origin, Vector3 rayDir, int lightCount)
    {
        Vector3 incidentLight = Vector3.Zero;

        float skyFactor = MathF.Max(0.0f, Vector3.Dot(rayDir, Vector3.UnitY));
        incidentLight += SKY_RADIANCE * skyFactor;

        for (int i = 0; i < lightCount; i++)
        {
            ref readonly var light = ref LightCache[i];
            Vector3 lightToProbe = origin - light.Position;
            float dist = lightToProbe.Length();

            if (dist < 0.0001f && light.LightType != LightType.Directional)
                continue; // Avoid division by zero when probe is inside light center

            if (dist > light.Range && light.LightType != LightType.Directional)
                continue;

            Vector3 lightDir = Vector3.Normalize(-lightToProbe);
            float cosTheta = MathF.Max(0.0f, Vector3.Dot(rayDir, lightDir));

            if (cosTheta <= 0.0f) continue;

            Vector3 lightColor = light.Color * light.Intensity;

            switch (light.LightType)
            {
                case LightType.Directional:
                    float dirMatch = MathF.Max(0.0f, Vector3.Dot(rayDir, -light.Forward));
                    incidentLight += lightColor * dirMatch;
                    break;

                case LightType.Point:
                    float attenuation = 1.0f / (1.0f + 0.09f * dist + 0.032f * dist * dist);
                    incidentLight += lightColor * cosTheta * attenuation;
                    break;

                case LightType.Spot:
                    float spotCos = Vector3.Dot(-lightDir, light.Forward);
                    float innerCos = MathF.Cos(light.InnerConeAngle);
                    float outerCos = MathF.Cos(light.OuterConeAngle);

                    if (spotCos > outerCos)
                    {
                        float spotIntensity = MathF.Min(MathF.Max((spotCos - outerCos) / (innerCos - outerCos), 0.0f), 1.0f);
                        float spotAtten = (1.0f / (1.0f + 0.09f * dist + 0.032f * dist * dist)) * spotIntensity;
                        incidentLight += lightColor * cosTheta * spotAtten;
                    }
                    break;
            }
        }

        return incidentLight;
    }

    /// <summary>
    /// Evaluates the 9 Real Spherical Harmonic basis functions (L0 and L1 and L2) for unit vector N.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EvaluateL2Basis(Vector3 N, Span<float> Y)
    {
        Y[0] = 0.282095f;

        Y[1] = -0.488603f * N.Y;
        Y[2] = 0.488603f * N.Z;
        Y[3] = -0.488603f * N.X;

        Y[4] = 1.092548f * N.X * N.Y;
        Y[5] = -1.092548f * N.Y * N.Z;
        Y[6] = 0.315392f * (3.0f * N.Z * N.Z - 1.0f);
        Y[7] = -1.092548f * N.X * N.Z;
        Y[8] = 0.546274f * (N.X * N.X - N.Y * N.Y);
    }
}