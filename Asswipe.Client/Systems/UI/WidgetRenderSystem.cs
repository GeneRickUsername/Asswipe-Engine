using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.UI;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Overlay-phase system: walks widget trees in draw order and emits panels (<see cref="WidgetPanelComponent"/>)
/// and text (<see cref="WidgetTextComponent"/>, via cached FontStashSharp fonts) into the <see cref="UiRenderer"/>,
/// then records the UI pass on top of the swapchain image. Panels in the world (<see cref="WorldPanelComponent"/>) are drawn
/// earlier, into the lit scene, unless they are in front of it.
/// </summary>
public sealed class WidgetRenderSystem : EntitySystem
{
    [Dependency] private UiRenderer _renderer = default!;
    [Dependency] private EntityIconSystem _icons = default!;
    [Dependency] private FontManager _fonts = default!;
    [Dependency] private VulkanContext _vulkan = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;

    private readonly List<Entity> _roots = new();

    public override void Update(float deltaTime)
    {
        var swapchain = _vulkan.PrimaryTarget.Swapchain;
        _renderer.BeginFrame(new Vector2(swapchain.Extent.Width, swapchain.Extent.Height));

        WidgetTree.CollectRoots(Core.World, _roots);
        var eye = RenderFrameContext.Eye;
        var view = RenderFrameContext.ViewFromEye.ToFloat();
        foreach (var root in _roots) // those in the world come first
        {
            if (!root.Has<WorldPanelComponent>()) _renderer.EndPanels();
            else
            {
                var panel = root.Get<WorldPanelComponent>();
                if (!panel.InFront || !WorldPanels.Seen(in panel, in eye)) continue;
                _renderer.BeginPanel(WorldPanels.Place(in panel, in eye, in view), panel.Pixels);
            }
            DrawWidget(root);
        }
        _renderer.EndPanels();

        _renderer.Render(RenderFrameContext.CommandBuffer, swapchain);
    }

    /// <summary>Draws the panels that things in the world can hide into the lit scene (see <see cref="UiRenderer.RenderScene"/>), before its glass.</summary>
    public void DrawInScene(CommandBuffer cmd)
    {
        var swapchain = _vulkan.PrimaryTarget.Swapchain;
        _renderer.BeginScene(new Vector2(swapchain.Extent.Width, swapchain.Extent.Height));
        WidgetTree.CollectRoots(Core.World, _roots);
        var eye = RenderFrameContext.Eye;
        var view = RenderFrameContext.ViewFromEye.ToFloat();
        foreach (var root in _roots)
        {
            if (!root.Has<WorldPanelComponent>()) continue;
            var panel = root.Get<WorldPanelComponent>();
            if (panel.InFront || !WorldPanels.Seen(in panel, in eye)) continue;
            _renderer.BeginPanel(WorldPanels.Place(in panel, in eye, in view), panel.Pixels);
            DrawWidget(root);
        }
        _renderer.RenderScene(cmd, swapchain.CurrentFrame);
    }

    private void DrawWidget(Entity widget)
    {
        if (!WidgetTree.IsVisible(widget)) return;

        var rect = widget.Get<WidgetRectComponent>();
        _renderer.SetClip(rect.ClipRect);

        if (widget.Has<WidgetPanelComponent>())
        {
            var panel = widget.Get<WidgetPanelComponent>();
            _renderer.DrawRect(rect.ComputedPosition, rect.ComputedSize, panel.Color, panel.CornerRadius, panel.BorderThickness, panel.BorderColor);
        }

        if (widget.Has<WidgetImageComponent>())
        {
            var image = widget.Get<WidgetImageComponent>();
            float side = MathF.Min(rect.ComputedSize.X, rect.ComputedSize.Y) - 2f * image.Inset;
            if (!string.IsNullOrEmpty(image.Icon) && _icons.TryGet(image.Icon, out var page, out var uv0, out var uv1))
                _renderer.DrawImage(page, rect.ComputedPosition + (rect.ComputedSize - new Vector2(side)) * 0.5f, new Vector2(side), uv0, uv1);
        }

        if (widget.Has<WidgetGraphComponent>())
            DrawGraph(widget.Get<WidgetGraphComponent>(), rect);

        if (widget.Has<WidgetTextComponent>())
        {
            var text = widget.Get<WidgetTextComponent>();

            if (widget.Has<WidgetTextInputComponent>())
                DrawTextInput(widget, text, rect);
            else
                DrawText(text, rect);
        }

        if (widget.Has<WidgetCanvasComponent>())
            DrawCanvas(widget.Get<WidgetCanvasComponent>());

        foreach (var child in widget.Get<WidgetComponent>().Children)
            DrawWidget(child);
    }

    /// <summary>Immediate-mode lines and dots (3D overlays); canvases are full-screen, so they draw unclipped.</summary>
    private void DrawCanvas(in WidgetCanvasComponent canvas)
    {
        if (canvas.Items == null || canvas.Items.Count == 0) return;
        _renderer.ResetClip();
        foreach (var item in canvas.Items)
        {
            if (item.Kind == CanvasPrimitiveKind.Line)
                _renderer.DrawLine(item.A, item.B, item.Size, item.Color);
            else
                _renderer.DrawRect(item.A - new Vector2(item.Size * 0.5f), new Vector2(item.Size), item.Color, item.Size * 0.5f);
        }
    }

    private void DrawTextInput(Entity widget, WidgetTextComponent text, in WidgetRectComponent rect)
    {
        var field = widget.Get<WidgetTextInputComponent>();
        bool focused = widget.Has<WidgetInteractableComponent>() && widget.Get<WidgetInteractableComponent>().IsFocused;
        if (field.Masked && text.Text != null) text.Text = new string('*', text.Text.Length);

        if (string.IsNullOrEmpty(text.Text))
        {
            var placeholder = text;
            placeholder.Text = field.Placeholder;
            placeholder.Color = text.Color with { W = text.Color.W * 0.45f };
            DrawText(placeholder, rect);
        }
        else
        {
            DrawText(text, rect);
        }

        if (!focused) return;

        var font = _fonts.GetFont(text.Font, text.FontSize);
        if (font == null) return;

        if (field.AllSelected && !string.IsNullOrEmpty(text.Text))
        {
            // Whole value selected: tint it so the user knows typing replaces it.
            Vector2 measured = FontManager.MeasureText(font, text.Text);
            Vector2 start = rect.ComputedPosition + new Vector2(text.Padding.X - 1f, text.Padding.Y);
            Vector2 size = new(MathF.Min(measured.X + 2f, rect.ComputedSize.X - text.Padding.X), rect.ComputedSize.Y - text.Padding.Y - text.Padding.W);
            _renderer.SetClip(WidgetTree.Intersect(rect.ClipRect, new Vector4(rect.ComputedPosition, rect.ComputedSize.X, rect.ComputedSize.Y)));
            _renderer.DrawRect(start, size, new Vector4(0.30f, 0.50f, 0.95f, 0.40f));
            _renderer.SetClip(rect.ClipRect);
            return;
        }

        if ((field.CaretBlink % 1.0f) > 0.55f) return;

        // Caret after the last character

        float lineHeight = font.LineHeight;
        float textWidth = string.IsNullOrEmpty(text.Text) ? 0f : FontManager.MeasureText(font, text.Text).X;
        Vector2 innerPos = rect.ComputedPosition + new Vector2(text.Padding.X, text.Padding.Y);
        Vector2 innerSize = rect.ComputedSize - new Vector2(text.Padding.X + text.Padding.Z, text.Padding.Y + text.Padding.W);

        float x = text.HorizontalAlignment switch
        {
            WidgetAlignment.Center => innerPos.X + (innerSize.X + textWidth) * 0.5f,
            WidgetAlignment.End => innerPos.X + innerSize.X,
            _ => innerPos.X + textWidth
        };
        float y = innerPos.Y + (innerSize.Y - lineHeight) * 0.5f;

        _renderer.SetClip(WidgetTree.Intersect(rect.ClipRect, new Vector4(rect.ComputedPosition, rect.ComputedSize.X, rect.ComputedSize.Y)));
        _renderer.DrawRect(new Vector2(x + 1f, y), new Vector2(2f, lineHeight), text.Color);
        _renderer.SetClip(rect.ClipRect);
    }

    private void DrawGraph(in WidgetGraphComponent graph, in WidgetRectComponent rect)
    {
        int count = Math.Min(graph.SampleCount, graph.Samples?.Length ?? 0);
        int layers = graph.StackSamples != null && graph.StackColors != null
            ? Math.Min(graph.StackLayers, graph.StackColors.Length)
            : 0;
        if (layers > 0 && (graph.StackStride < count || graph.StackSamples!.Length < layers * graph.StackStride))
            layers = 0; // malformed stack data: fall back to the plain bars

        if (count <= 0 || rect.ComputedSize.X <= 0f || rect.ComputedSize.Y <= 0f) return;

        float max = graph.MaxValue;
        if (max <= 0f)
        {
            max = graph.TargetLine;
            for (int i = 0; i < count; i++)
            {
                max = MathF.Max(max, SafeValue(graph.Samples![i]));
                if (layers > 0) max = MathF.Max(max, ColumnStackTotal(graph, layers, i));
            }
            max = MathF.Max(max * 1.1f, 0.001f);
        }

        _renderer.SetClip(WidgetTree.Intersect(rect.ClipRect, new Vector4(rect.ComputedPosition, rect.ComputedSize.X, rect.ComputedSize.Y)));

        float barWidth = rect.ComputedSize.X / count;
        float drawWidth = MathF.Max(1f, barWidth - (barWidth > 3f ? 1f : 0f));
        float bottom = rect.ComputedPosition.Y + rect.ComputedSize.Y;
        float pxPerUnit = rect.ComputedSize.Y / max;

        for (int i = 0; i < count; i++)
        {
            float x = rect.ComputedPosition.X + i * barWidth;
            float value = SafeValue(graph.Samples![i]);
            float height = MathF.Min(value / max, 1f) * rect.ComputedSize.Y;

            if (layers == 0)
            {
                if (height < 0.5f) continue;
                Vector4 color = value > graph.WarnThreshold ? graph.WarnColor : graph.BarColor;
                _renderer.DrawRect(new Vector2(x, bottom - height), new Vector2(drawWidth, height), color);
                continue;
            }

            // Neutral, faint total behind the stack: time no system accounts for (present, waits) is the grey above
            // the coloured layers. Kept colourless so it never reads as one of the series.
            if (height >= 0.5f)
                _renderer.DrawRect(new Vector2(x, bottom - height), new Vector2(drawWidth, height), new Vector4(0.55f, 0.55f, 0.58f, 0.22f));

            // Stack bottom-up; segments accumulate in float so sub-pixel layers still push the next one up.
            float y = bottom;
            float top = rect.ComputedPosition.Y;
            for (int l = 0; l < layers; l++)
            {
                float v = SafeValue(graph.StackSamples![l * graph.StackStride + i]);
                float h = v * pxPerUnit;
                if (h <= 0f) continue;

                float segTop = MathF.Max(top, y - h);
                if (y - segTop >= 0.5f)
                    _renderer.DrawRect(new Vector2(x, segTop), new Vector2(drawWidth, y - segTop), graph.StackColors![l]);
                y = segTop;
                if (y <= top) break;
            }
        }

        if (graph.TargetLine > 0f && graph.TargetLine < max)
        {
            float y = bottom - graph.TargetLine / max * rect.ComputedSize.Y;
            _renderer.DrawRect(new Vector2(rect.ComputedPosition.X, y), new Vector2(rect.ComputedSize.X, 1f), graph.TargetLineColor);
        }

        _renderer.SetClip(rect.ClipRect);
    }

    private static float SafeValue(float v) => float.IsFinite(v) && v > 0f ? v : 0f;

    private static float ColumnStackTotal(in WidgetGraphComponent graph, int layers, int column)
    {
        float sum = 0f;
        for (int l = 0; l < layers; l++)
            sum += SafeValue(graph.StackSamples[l * graph.StackStride + column]);
        return sum;
    }

    private void DrawText(in WidgetTextComponent text, in WidgetRectComponent rect)
    {
        if (string.IsNullOrEmpty(text.Text)) return;

        var font = _fonts.GetFont(text.Font, text.FontSize);
        if (font == null) return;

        Vector2 innerPos = rect.ComputedPosition + new Vector2(text.Padding.X, text.Padding.Y);
        Vector2 innerSize = rect.ComputedSize - new Vector2(text.Padding.X + text.Padding.Z, text.Padding.Y + text.Padding.W);

        // Skip expensive FontStashSharp MeasureText shaping pass whenever alignment only needs single-line height!
        bool needWidth = text.HorizontalAlignment != WidgetAlignment.Start;
        bool needHeight = text.VerticalAlignment != WidgetAlignment.Start && text.Text.IndexOf('\n') >= 0;
        Vector2 textSize = (needWidth || needHeight)
            ? FontManager.MeasureText(font, text.Text)
            : new Vector2(0f, font.LineHeight);

        float x = text.HorizontalAlignment switch
        {
            WidgetAlignment.Center => innerPos.X + (innerSize.X - textSize.X) * 0.5f,
            WidgetAlignment.End => innerPos.X + innerSize.X - textSize.X,
            _ => innerPos.X
        };

        float y = text.VerticalAlignment switch
        {
            WidgetAlignment.Center => innerPos.Y + (innerSize.Y - textSize.Y) * 0.5f,
            WidgetAlignment.End => innerPos.Y + innerSize.Y - textSize.Y,
            _ => innerPos.Y
        };

        // Clip text to its own rect as well as inherited clipping.
        _renderer.SetClip(WidgetTree.Intersect(rect.ClipRect, new Vector4(rect.ComputedPosition, rect.ComputedSize.X, rect.ComputedSize.Y)));
        _renderer.DrawText(font, text.Text, new Vector2(x, y), text.Color);
        _renderer.SetClip(rect.ClipRect);
    }
}
