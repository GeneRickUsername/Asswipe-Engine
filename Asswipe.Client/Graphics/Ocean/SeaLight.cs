using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Shared.Components.Planet;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>What the sea near the camera does to light on its way down (in ProbePlaces of probes.glsl). All zero without one.</summary>
/// <param name="From">The camera, w the radius of the sea (m).</param>
/// <param name="Up">Away from the middle of the planet there, w how high the camera is over the still water (m).</param>
/// <param name="Takes">The share of each colour a metre of water takes, w how much murk it adds.</param>
/// <param name="Murk">The light of the murk right under the surface.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct SeaLight(Vector4 From, Vector4 Up, Vector4 Takes, Vector4 Murk)
{
    /// <summary>The light that the murk right under the surface throws all round.</summary>
    /// <param name="sun">Sunlight on a surface that faces it.</param>
    /// <param name="height">Sine of how high the sun stands.</param>
    public static Vector3 MurkOf(in OceanComponent ocean, in SkyLight sky, Vector3 sun, float height)
        => ocean.MurkColor * (sky.Radiance + sun * sky.SunShare * (MathF.Max(height, 0f) * ocean.MurkSun));
}
