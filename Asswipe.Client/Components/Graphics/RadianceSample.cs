using System.Numerics;
using Asswipe.Engine;

namespace Asswipe.Client.Components.Graphics;

// Ensure RadianceSample is also an unmanaged struct (only primitives/Vector3)
public struct RadianceSample
{
    public Vector3 Direction;
    public Vector3 Radiance;
}

