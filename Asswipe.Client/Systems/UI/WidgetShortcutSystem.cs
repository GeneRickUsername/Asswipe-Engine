using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>Clicks a button when its keys are pressed (<see cref="WidgetShortcutComponent"/>). A field that is being typed in takes its value first.</summary>
public sealed class WidgetShortcutSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    private static readonly QueryDescription Buttons = new QueryDescription().WithAll<WidgetShortcutComponent, WidgetClickActionComponent, WidgetComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -84; // after WidgetTextInputSystem, which hands in a field that lost the focus

    private Entity _next = Entity.Null;

    public override void Update(float deltaTime)
    {
        if (_next != Entity.Null)
        {
            Click(_next);
            _next = Entity.Null;
        }
        if (!Input.IsKeyDownRaw(Key.ControlLeft) && !Input.IsKeyDownRaw(Key.ControlRight)) return;

        var pressed = Entity.Null;
        Core.World.Query(in Buttons, (Entity widget, ref WidgetShortcutComponent shortcut) =>
        {
            if (Enum.TryParse<Key>(shortcut.Key, true, out var key) && Input.IsKeyPressedRaw(key) && OnScreen(widget)) pressed = widget;
        });
        if (pressed == Entity.Null) return;
        if (_interaction.FocusedWidget == Entity.Null) { Click(pressed); return; }
        _interaction.Focus(Entity.Null);
        _next = pressed;
    }

    private static bool OnScreen(Entity widget)
    {
        for (var at = widget; at != Entity.Null && at.IsAlive() && at.Has<WidgetComponent>(); at = at.Get<WidgetComponent>().Parent)
            if (!at.Get<WidgetComponent>().Visible) return false;
        return widget.IsAlive();
    }

    private static void Click(Entity widget)
    {
        if (!OnScreen(widget)) return;
        var ev = new WidgetClickedEvent(widget, widget.Get<WidgetClickActionComponent>().Action);
        EventBus.Send(ref ev);
    }
}
