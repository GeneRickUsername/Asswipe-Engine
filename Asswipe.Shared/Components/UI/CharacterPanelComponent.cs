using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>How the character panel looks.</summary>
public struct CharacterPanelComponent : IComponent
{
    /// <summary>Lines shown at once. The wheel reaches the rest.</summary>
    public int Rows = 28;
    /// <summary>At the bottom while the mouse is on no entry: when everything fits, and when it doesn't.</summary>
    public string Hint = string.Empty, ScrollHint = string.Empty;
    public Vector4 TitleColor = Vector4.One, TextColor = Vector4.One, DimColor = Vector4.One;

    public CharacterPanelComponent() { }
}
