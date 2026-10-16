using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

// Ensure RadianceSample is also an unmanaged struct (only primitives/Vector3)
public struct RadianceSample
{
    public Vector3 Direction;
    public Vector3 Radiance;
}

// Fixed struct - zero pointers or managed references
public unsafe struct RadianceProbeGatherComponent : IComponent
{
    public const int MaxSamples = 64;
    public fixed byte SamplesData[64 * 24]; // 64 * sizeof(RadianceSample) where Vector3 + Vector3 = 24 bytes

    public Span<RadianceSample> Samples
    {
        get
        {
            fixed (byte* ptr = SamplesData)
            {
                return new Span<RadianceSample>(ptr, MaxSamples);
            }
        }
    }
}
