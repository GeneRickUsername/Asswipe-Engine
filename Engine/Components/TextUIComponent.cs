using System.Numerics;

namespace Asswipe.Engine.Components;

public struct TextUIComponent : IComponent
{
    public string Text;
    public string FontPath;
    public float FontSize;
    public Vector2 ScreenPosition; // (x, y) in screen space or 2D anchor
    public Vector4 Color;
    public bool IsDirty;
}