using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Engine;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Resolves every widget's <see cref="WidgetRectComponent.ComputedPosition"/>/<see cref="WidgetRectComponent.ComputedSize"/>
/// and clip rect each frame, starting at <see cref="WidgetRootComponent"/> entities laid out against the framebuffer (or the canvas of their <see cref="WorldPanelComponent"/>).
///
/// - Free widgets use anchors/pivot/position/size (see WidgetRectComponent).
/// - Children of a <see cref="WidgetLayoutComponent"/> are stacked by the parent.
/// - Zero-size axes are auto-sized from content: stacked children, or text measured through FontStashSharp.
/// </summary>
public sealed class WidgetLayoutSystem : EntitySystem
{
    [Dependency] private FontManager _fonts = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -100;

    private readonly List<Entity> _roots = new();
    private readonly Dictionary<Entity, Vector2> _preferredSizeCache = new();
    private readonly Dictionary<(string Font, float Size, string Text), Vector2> _textMeasureCache = new(256);

    public override void Update(float deltaTime)
    {
        var framebuffer = Input.FramebufferSize;
        if (framebuffer.X <= 0 || framebuffer.Y <= 0) return;

        Vector2 screenSize = new(framebuffer.X, framebuffer.Y);
        Vector4 screenRect = new(0, 0, screenSize.X, screenSize.Y);

        _preferredSizeCache.Clear();
        WidgetTree.CollectRoots(Core.World, _roots);

        foreach (var root in _roots)
        {
            if (!WidgetTree.IsVisible(root)) continue;

            if (root.Has<WorldPanelComponent>())
            {
                var canvas = root.Get<WorldPanelComponent>().Pixels;
                PlaceAnchored(root, Vector2.Zero, canvas, new Vector4(0f, 0f, canvas.X, canvas.Y));
            }
            else PlaceAnchored(root, Vector2.Zero, screenSize, screenRect);
        }
    }

    // =========================================================================
    // ARRANGE (top-down)
    // =========================================================================

    private void PlaceAnchored(Entity widget, Vector2 parentPos, Vector2 parentSize, Vector4 clip)
    {
        ref var rect = ref widget.Get<WidgetRectComponent>();
        Vector2 preferred = GetPreferredSize(widget, layoutManaged: false);

        Vector2 anchorMin = parentPos + parentSize * rect.AnchorMin;
        Vector2 anchorMax = parentPos + parentSize * rect.AnchorMax;
        Vector2 stretch = anchorMax - anchorMin;

        // For stretched axes Size is a delta; for fixed axes 'stretch' is 0 and preferred is the full size.
        Vector2 size = Vector2.Max(Vector2.Zero, stretch + preferred);
        Vector2 pivotPoint = anchorMin + stretch * rect.Pivot + rect.Position;
        Vector2 topLeft = pivotPoint - size * rect.Pivot;

        SetComputed(widget, topLeft, size, clip);
    }

    private void SetComputed(Entity widget, Vector2 position, Vector2 size, Vector4 clip)
    {
        ref var rect = ref widget.Get<WidgetRectComponent>();
        rect.ComputedPosition = position;
        rect.ComputedSize = size;
        rect.ClipRect = clip;

        Vector4 childClip = rect.ClipChildren
            ? WidgetTree.Intersect(clip, new Vector4(position, size.X, size.Y))
            : clip;

        ArrangeChildren(widget, position, size, childClip);
    }

    private void ArrangeChildren(Entity widget, Vector2 position, Vector2 size, Vector4 clip)
    {
        var children = widget.Get<WidgetComponent>().Children;
        if (children.Count == 0) return;

        if (!widget.Has<WidgetLayoutComponent>())
        {
            foreach (var child in children)
            {
                if (WidgetTree.IsVisible(child))
                    PlaceAnchored(child, position, size, clip);
            }
            return;
        }

        var layout = widget.Get<WidgetLayoutComponent>();
        bool vertical = layout.Direction == WidgetLayoutDirection.Vertical;

        Vector2 contentPos = position + new Vector2(layout.Padding.X, layout.Padding.Y);
        Vector2 contentSize = Vector2.Max(Vector2.Zero, size - new Vector2(layout.Padding.X + layout.Padding.Z, layout.Padding.Y + layout.Padding.W));
        float availableMain = vertical ? contentSize.Y : contentSize.X;
        float availableCross = vertical ? contentSize.X : contentSize.Y;

        // Measure the run
        int visibleCount = 0;
        float totalMain = 0f;
        foreach (var child in children)
        {
            if (!WidgetTree.IsVisible(child)) continue;
            Vector2 pref = GetPreferredSize(child, layoutManaged: true);
            totalMain += vertical ? pref.Y : pref.X;
            visibleCount++;
        }

        if (visibleCount == 0) return;
        totalMain += layout.Spacing * (visibleCount - 1);

        float extra = availableMain - totalMain;
        float cursor = layout.MainAlignment switch
        {
            WidgetAlignment.Center => MathF.Max(0f, extra) * 0.5f,
            WidgetAlignment.End => MathF.Max(0f, extra),
            _ => 0f
        };
        float growPerChild = layout.MainAlignment == WidgetAlignment.Stretch && extra > 0f ? extra / visibleCount : 0f;

        foreach (var child in children)
        {
            if (!WidgetTree.IsVisible(child)) continue;

            Vector2 pref = GetPreferredSize(child, layoutManaged: true);
            float main = (vertical ? pref.Y : pref.X) + growPerChild;
            float crossPref = vertical ? pref.X : pref.Y;
            float cross = layout.CrossAlignment == WidgetAlignment.Stretch ? availableCross : MathF.Min(crossPref, availableCross);

            float crossOffset = layout.CrossAlignment switch
            {
                WidgetAlignment.Center => (availableCross - cross) * 0.5f,
                WidgetAlignment.End => availableCross - cross,
                _ => 0f
            };

            Vector2 childPos = vertical
                ? contentPos + new Vector2(crossOffset, cursor)
                : contentPos + new Vector2(cursor, crossOffset);
            Vector2 childSize = vertical ? new Vector2(cross, main) : new Vector2(main, cross);

            SetComputed(child, childPos, childSize, clip);
            cursor += main + layout.Spacing;
        }
    }

    // =========================================================================
    // MEASURE (bottom-up, memoized per frame)
    // =========================================================================

    private Vector2 GetPreferredSize(Entity widget, bool layoutManaged)
    {
        if (_preferredSizeCache.TryGetValue(widget, out var cached))
            return cached;

        var rect = widget.Get<WidgetRectComponent>();
        Vector2 size = rect.Size;

        // Stretched anchors make Size a delta, so auto-sizing only applies to fixed (or layout-managed) axes.
        bool autoX = size.X <= 0f && (layoutManaged || rect.AnchorMin.X == rect.AnchorMax.X);
        bool autoY = size.Y <= 0f && (layoutManaged || rect.AnchorMin.Y == rect.AnchorMax.Y);

        if (autoX || autoY)
        {
            Vector2 content = GetContentSize(widget);
            if (autoX) size.X = content.X;
            if (autoY) size.Y = content.Y;
        }

        _preferredSizeCache[widget] = size;
        return size;
    }

    private Vector2 GetContentSize(Entity widget)
    {
        if (widget.Has<WidgetLayoutComponent>())
        {
            var layout = widget.Get<WidgetLayoutComponent>();
            bool vertical = layout.Direction == WidgetLayoutDirection.Vertical;
            float main = 0f, cross = 0f;
            int count = 0;

            foreach (var child in widget.Get<WidgetComponent>().Children)
            {
                if (!WidgetTree.IsVisible(child)) continue;
                Vector2 pref = GetPreferredSize(child, layoutManaged: true);
                main += vertical ? pref.Y : pref.X;
                cross = MathF.Max(cross, vertical ? pref.X : pref.Y);
                count++;
            }

            if (count > 1) main += layout.Spacing * (count - 1);

            Vector2 content = vertical ? new Vector2(cross, main) : new Vector2(main, cross);
            return content + new Vector2(layout.Padding.X + layout.Padding.Z, layout.Padding.Y + layout.Padding.W);
        }

        if (widget.Has<WidgetTextComponent>())
        {
            var text = widget.Get<WidgetTextComponent>();
            string str = text.Text ?? string.Empty;
            string fontKey = text.Font ?? string.Empty;
            var cacheKey = (fontKey, text.FontSize, str);
            if (!_textMeasureCache.TryGetValue(cacheKey, out var measured))
            {
                if (_textMeasureCache.Count > 1024) _textMeasureCache.Clear();
                measured = _fonts.MeasureString(text.Font, text.FontSize, str);
                _textMeasureCache[cacheKey] = measured;
            }
            return measured + new Vector2(text.Padding.X + text.Padding.Z, text.Padding.Y + text.Padding.W);
        }

        return Vector2.Zero;
    }
}
