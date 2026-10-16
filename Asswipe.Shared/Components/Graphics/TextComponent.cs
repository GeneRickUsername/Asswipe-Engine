using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

public struct TextComponent : IComponent
{
    public string Text;
    public string FontPath;
    public float FontSize;
    public Vector2 ScreenPosition;
    public Vector4 Color;

    public bool IsDirty;
    public bool MeshCreated;
}
