using System.Numerics;

namespace Asswipe.Engine.Components.Graphics;

public struct RadianceSample
{
    public Vector3 Direction;
    public Vector3 Radiance;
}

public struct RadianceProbeGatherComponent : IComponent
{
    public RadianceSample[] Samples;
}