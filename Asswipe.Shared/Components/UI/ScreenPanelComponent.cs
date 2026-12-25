using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>On the widget a machine's or device's screen is drawn with (<c>- type: ScreenPanel</c>): how its text is laid out and colored.</summary>
public struct ScreenPanelComponent : IComponent
{
    /// <summary>The room one letter and one row take, and what is left free at the sides (canvas px).</summary>
    public float ColumnWidth = 18f, RowHeight = 40f, Margin = 24f;
    public Vector4 TextColor = Vector4.One, ButtonColor = Vector4.One, PointedColor = Vector4.One;
    /// <summary>What is behind the text of a button, and that of one pointed at.</summary>
    public Vector4 ButtonBack = default, PointedBack = default;

    public ScreenPanelComponent() { }
}
