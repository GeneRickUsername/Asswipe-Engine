using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.UI;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Overlay-phase system: walks widget trees in draw order and emits panels (<see cref="WidgetPanelComponent"/>)
/// and text (<see cref="WidgetTextComponent"/>, via cached FontStashSharp fonts) into the <see cref="UiRenderer"/>,
/// then records the UI pass on top of the swapchain image.
/// </summary>
public sealed class WidgetRenderSystem : EntitySystem
{
    [Dependency] private UiRenderer _renderer = default!;
    [Dependency] private FontManager _fonts = default!;
    [Dependency] private VulkanContext _vulkan = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;

    private readonly List<Entity> _roots = new();

    public override void Update(float deltaTime)
    {
        var swapchain = _vulkan.PrimaryTarget.Swapchain;
        _renderer.BeginFrame(new Vector2(swapchain.Extent.Width, swapchain.Extent.Height));

        WidgetTree.CollectRoots(Core.World, _roots);
        foreach (var root in _roots)
            DrawWidget(root);

        _renderer.Render(RenderFrameContext.CommandBuffer, swapchain);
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

        if (widget.Has<WidgetTextComponent>())
            DrawText(widget.Get<WidgetTextComponent>(), rect);

        foreach (var child in widget.Get<WidgetComponent>().Children)
            DrawWidget(child);
    }

    private void DrawText(in WidgetTextComponent text, in WidgetRectComponent rect)
    {
        if (string.IsNullOrEmpty(text.Text)) return;

        var font = _fonts.GetFont(text.Font, text.FontSize);
        if (font == null) return;

        Vector2 textSize = FontManager.MeasureText(font, text.Text);
        Vector2 innerPos = rect.ComputedPosition + new Vector2(text.Padding.X, text.Padding.Y);
        Vector2 innerSize = rect.ComputedSize - new Vector2(text.Padding.X + text.Padding.Z, text.Padding.Y + text.Padding.W);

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
