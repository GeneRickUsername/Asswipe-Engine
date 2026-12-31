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

    /// <summary>How far the picture is in front of the face it is on (m); below 0 where the face has a rim that stands out.</summary>
    public float Lift = 0.001f;
    /// <summary>The glass over the picture (an entity a metre in size), how far its back is in front of the face, and how thick it is (m). None: no glass.</summary>
    public string? Pane = null;
    public float PaneGap = 0.002f, PaneThickness = 0.003f;

    public ScreenPanelComponent() { }
}
