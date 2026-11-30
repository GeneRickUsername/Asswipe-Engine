using System.Numerics;

namespace Asswipe.Shared.Components.Graphics;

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

