using System.Numerics;
using Asswipe.Engine;

namespace Asswipe.Client.Components.Graphics;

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

