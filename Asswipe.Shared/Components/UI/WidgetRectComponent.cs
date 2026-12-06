using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Anchored rectangle in framebuffer pixels (origin top-left, +Y down).
///
/// The anchor rect is <c>parent.min + parent.size * AnchorMin</c> .. <c>parent.min + parent.size * AnchorMax</c>.
/// Final size is <c>(anchorMax - anchorMin) + Size</c>; the pivot point sits at the anchor rect's pivot plus
/// <see cref="Position"/>. With equal anchors this is a fixed-size box; with stretched anchors <see cref="Size"/>
/// is a delta (e.g. <c>[-20, -20]</c> = 10px inset on each side).
///
/// A zero <see cref="Size"/> axis on a non-stretched anchor is "auto": the layout system sizes it to content
/// (children of a WidgetLayout, or measured WidgetText).
///
/// Widgets whose parent has a WidgetLayout ignore anchors/position; the parent places them.
/// </summary>
public struct WidgetRectComponent : IComponent
{
    public Vector2 AnchorMin;
    public Vector2 AnchorMax;
    public Vector2 Pivot;
    public Vector2 Position;
    public Vector2 Size;

    /// <summary>Clip descendants (rendering and hit-testing) to this rect.</summary>
    public bool ClipChildren;

    // --- Written by WidgetLayoutSystem ---
    [YamlDotNet.Serialization.YamlIgnore] public Vector2 ComputedPosition;
    [YamlDotNet.Serialization.YamlIgnore] public Vector2 ComputedSize;

    /// <summary>Effective clip rect (x, y, width, height) inherited from clipping ancestors.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public Vector4 ClipRect;

    public WidgetRectComponent()
    {
        AnchorMin = Vector2.Zero;
        AnchorMax = Vector2.Zero;
        Pivot = Vector2.Zero;
        Position = Vector2.Zero;
        Size = Vector2.Zero;
        ClipChildren = false;
        ComputedPosition = Vector2.Zero;
        ComputedSize = Vector2.Zero;
        ClipRect = new Vector4(0, 0, float.MaxValue, float.MaxValue);
    }

    public readonly bool Contains(Vector2 point)
    {
        bool insideRect = point.X >= ComputedPosition.X && point.Y >= ComputedPosition.Y &&
                          point.X < ComputedPosition.X + ComputedSize.X && point.Y < ComputedPosition.Y + ComputedSize.Y;

        bool insideClip = point.X >= ClipRect.X && point.Y >= ClipRect.Y &&
                          point.X < ClipRect.X + ClipRect.Z && point.Y < ClipRect.Y + ClipRect.W;

        return insideRect && insideClip;
    }
}
