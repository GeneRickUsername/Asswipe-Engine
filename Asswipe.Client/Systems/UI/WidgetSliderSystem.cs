using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI;

/// <summary>Moves <see cref="WidgetSliderComponent"/>s with the mouse and draws how full they are. Right after WidgetInteractionSystem.</summary>
public sealed class WidgetSliderSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -89;

    private static readonly QueryDescription Sliders = new QueryDescription()
        .WithAll<WidgetSliderComponent, WidgetInteractableComponent, WidgetRectComponent>();

    private readonly List<WidgetSliderEvent> _moved = new();

    public override void Update(float deltaTime)
    {
        _moved.Clear();
        Core.World.Query(in Sliders, (Entity e, ref WidgetSliderComponent slider, ref WidgetInteractableComponent mouse, ref WidgetRectComponent rect) =>
        {
            bool done = slider.IsSliding && !mouse.IsPressed;
            slider.IsSliding = mouse.IsPressed;
            if (mouse.IsPressed && rect.ComputedSize.X > 0f)
            {
                float value = slider.ValueAt((Input.MousePosition.X - rect.ComputedPosition.X) / rect.ComputedSize.X);
                if (value != slider.Value) _moved.Add(new WidgetSliderEvent(e, slider.Action, slider.Value = value, false));
            }
            if (done) _moved.Add(new WidgetSliderEvent(e, slider.Action, slider.Value, true));

            var fill = Proto.FindWidget(e, WidgetSliderComponent.FillName);
            if (fill.IsAlive()) fill.Get<WidgetRectComponent>().AnchorMax.X = slider.Fraction;
        });
        foreach (var moved in _moved)
        {
            var ev = moved;
            EventBus.Send(ref ev);
        }
    }
}
