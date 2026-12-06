using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI;

/// <summary>Applies <see cref="WidgetStateColorsComponent"/> to <see cref="WidgetPanelComponent.Color"/> from interaction state.</summary>
public sealed class WidgetVisualStateSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -80; // after WidgetInteractionSystem

    private readonly QueryDescription _query = new QueryDescription()
        .WithAll<WidgetStateColorsComponent, WidgetPanelComponent, WidgetInteractableComponent>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _query, (ref WidgetStateColorsComponent colors, ref WidgetPanelComponent panel, ref WidgetInteractableComponent state) =>
        {
            panel.Color = !state.Enabled ? colors.Disabled
                : state.IsPressed ? colors.Pressed
                : state.IsHovered ? colors.Hovered
                : colors.Normal;
        });
    }
}
