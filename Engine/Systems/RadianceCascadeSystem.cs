using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;

namespace Asswipe.Engine.Systems;

public sealed partial class RadianceCascadeSystem : EntitySystem
{
    private const int DEFAULT_SAMPLE_COUNT = 64; // Rays traced per probe
    private static readonly Vector3 SKY_RADIANCE = new Vector3(0.2f, 0.45f, 0.8f) * 0.5f; // Ambient sky falloff

    public override void RegisterSystem(World world)
    {
        // =========================================================================
        // 1. RADIANCE CASCADE GATHER SYSTEM
        // =========================================================================
        // Traces ray samples around each probe to accumulate incident radiance
        world.System<TransformComponent, LightProbeComponent>("CascadeSystem")
            .Kind(Ecs.OnUpdate)
            .Each((Entity entity, ref TransformComponent transform, ref LightProbeComponent probe) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                // Ensure temporary gathering buffer component exists on the probe entity
                if (!entity.Has<RadianceProbeGatherComponent>())
                {
                    entity.Add<RadianceProbeGatherComponent>();
                    return;
                }

                ref var gatherComp = ref entity.GetMut<RadianceProbeGatherComponent>();
                if (gatherComp.Samples is not { } || gatherComp.Samples.Count() <= 0)
                    gatherComp.Samples = new RadianceSample[DEFAULT_SAMPLE_COUNT];

                Vector3 probePos = transform.WorldMatrix.Translation;

                // Fibonacci sphere ray distribution for uniform directional sampling
                float goldenRatio = (1.0f + MathF.Sqrt(5.0f)) / 2.0f;

                for (int i = 0; i < gatherComp.Samples.Length; i++)
                {
                    float theta = 2.0f * MathF.PI * i / goldenRatio;
                    float phi = MathF.Acos(1.0f - 2.0f * (i + 0.5f) / gatherComp.Samples.Length);

                    Vector3 rayDir = new Vector3(
                        MathF.Cos(theta) * MathF.Sin(phi),
                        MathF.Sin(theta) * MathF.Sin(phi),
                        MathF.Cos(phi)
                    );

                    // Trace light sources in scene against current ray direction
                    Vector3 accumulatedRadiance = GatherRayRadiance(world, probePos, rayDir);

                    gatherComp.Samples[i] = new RadianceSample
                    {
                        Direction = rayDir,
                        Radiance = accumulatedRadiance
                    };
                }
            });

        // =========================================================================
        // 2. SPHERICAL HARMONICS ENCODING SYSTEM
        // =========================================================================
        // Projects ray samples to L2 SH and streams them into host-mapped GPU memory
        world.System<TransformComponent, LightProbeComponent, RadianceProbeGatherComponent>("SphericalHarmonicsEncodingSystem")
            .Kind(Ecs.OnStore)
            .Each((Entity entity, ref TransformComponent transform, ref LightProbeComponent probe, ref RadianceProbeGatherComponent gatherComp) =>
            {
                if (!world.Has<RenderFrameContextComponent>()) return;

                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();
                ref var lightCtx = ref frameCtx.LightBufferContext;

                unsafe
                {
                    if (lightCtx.HostProbesPtr == null || lightCtx.ActiveProbeCount >= lightCtx.MaxProbes)
                        return;

                    Vector3 worldPos = transform.WorldMatrix.Translation;

                    // Evaluate L2 SH Coefficients via Monte Carlo Integration over ray samples
                    Span<Vector3> shCoefficients = stackalloc Vector3[9];
                    shCoefficients.Clear();

                    Span<float> Y = stackalloc float[9];
                    int sampleCount = gatherComp.Samples.Length;

                    // Differential solid angle weight (4 * pi / N)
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

                    // Directly update the ECS component's internal coefficients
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
            });
    }

    /// <summary>
    /// Calculates incoming incident radiance along a direction ray by evaluating active lights and environment.
    /// </summary>
    private static Vector3 GatherRayRadiance(World world, Vector3 origin, Vector3 rayDir)
    {
        Vector3 incidentLight = Vector3.Zero;

        // Add Sky Hemisphere contribution
        float skyFactor = MathF.Max(0.0f, Vector3.Dot(rayDir, Vector3.UnitY));
        incidentLight += SKY_RADIANCE * skyFactor;

        // Iterate scene lights and evaluate direct contribution into probe location
        world.Query<TransformComponent, LightComponent>().Each((ref TransformComponent lightTransform, ref LightComponent light) =>
        {
            Vector3 lightPos = lightTransform.WorldMatrix.Translation;
            Vector3 lightToProbe = origin - lightPos;
            float dist = lightToProbe.Length();

            if (dist > light.Range && light.LightType != LightType.Directional)
                return;

            Vector3 lightDir = Vector3.Normalize(-lightToProbe);
            float cosTheta = MathF.Max(0.0f, Vector3.Dot(rayDir, lightDir));

            if (cosTheta <= 0.0f) return;

            Vector3 lightColor = light.Color * light.Intensity;

            switch (light.LightType)
            {
                case LightType.Directional:
                    Vector3 dirForward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, lightTransform.WorldMatrix));
                    float dirMatch = MathF.Max(0.0f, Vector3.Dot(rayDir, -dirForward));
                    incidentLight += lightColor * dirMatch;
                    break;

                case LightType.Point:
                    float attenuation = 1.0f / (1.0f + 0.09f * dist + 0.032f * dist * dist);
                    incidentLight += lightColor * cosTheta * attenuation;
                    break;

                case LightType.Spot:
                    Vector3 spotForward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, lightTransform.WorldMatrix));
                    float spotCos = Vector3.Dot(-lightDir, spotForward);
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
        });

        return incidentLight;
    }

    /// <summary>
    /// Evaluates the 9 Real Spherical Harmonic basis functions (L0 and L1 and L2) for unit vector N.
    /// </summary>
    private static void EvaluateL2Basis(Vector3 N, Span<float> Y)
    {
        // Band 0
        Y[0] = 0.282095f;

        // Band 1
        Y[1] = -0.488603f * N.Y;
        Y[2] = 0.488603f * N.Z;
        Y[3] = -0.488603f * N.X;

        // Band 2
        Y[4] = 1.092548f * N.X * N.Y;
        Y[5] = -1.092548f * N.Y * N.Z;
        Y[6] = 0.315392f * (3.0f * N.Z * N.Z - 1.0f);
        Y[7] = -1.092548f * N.X * N.Z;
        Y[8] = 0.546274f * (N.X * N.X - N.Y * N.Y);
    }
}