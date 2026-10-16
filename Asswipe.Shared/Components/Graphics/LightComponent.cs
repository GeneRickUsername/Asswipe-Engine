using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

public enum LightType : byte
{
    Directional = 0,
    Point = 1,
    Spot = 2,
}

public struct LightComponent : IComponent
{
    public LightType LightType;
    public Vector3 Color;
    public float Intensity;
    public float Range;

    // Spot Light Params (in Radians)
    public float InnerConeAngle;
    public float OuterConeAngle;
    public int ShadowIndex;
}
