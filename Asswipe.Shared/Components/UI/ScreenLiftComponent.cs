using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>On the widget of a screen (<c>- type: ScreenLift</c>): how its picture comes out of the glass when its device is looked at.</summary>
public struct ScreenLiftComponent : IComponent
{
    /// <summary>How long it takes (s).</summary>
    public float Seconds = 0.2f;
    /// <summary>The most of the picture's height and width it takes up, and the gap between it and the glass (share of the height).</summary>
    public float MostHeight = 0.5f, MostWidth = 0.6f, Gap = 0.06f;
    /// <summary>The two rays from the glass to it: their width (px) and color.</summary>
    public float RayWidth = 1.5f;
    public Vector4 RayColor = Vector4.One;

    public ScreenLiftComponent() { }
}
