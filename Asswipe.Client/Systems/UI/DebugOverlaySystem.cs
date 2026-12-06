using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Example consumer of the widget system: spawns the "DebugOverlay" WidgetPrototype, keeps its labels updated
/// with frame timings, toggles it with F3 and closes the GLFW window when its Quit button is clicked.
/// </summary>
public sealed class DebugOverlaySystem : EntitySystem
{
    [Dependency] private GameWindow _window = default!;

    public const string OverlayPrototype = "DebugOverlay";

    private Entity _overlay = Entity.Null;
    private Entity _logicLabel = Entity.Null;
    private Entity _renderLabel = Entity.Null;
    private float _refreshTimer;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime)
    {
        if (_overlay == Entity.Null)
        {
            _overlay = Proto.SpawnWidget(OverlayPrototype, layer: 100);
            if (_overlay == Entity.Null) return;

            _logicLabel = Proto.FindWidget(_overlay, "LogicLabel");
            _renderLabel = Proto.FindWidget(_overlay, "RenderLabel");
        }

        if (!_overlay.IsAlive()) return;

        if (Input.IsKeyPressed(Key.F3) && !Input.IsKeyboardCapturedByUi)
        {
            ref var node = ref _overlay.Get<WidgetComponent>();
            node.Visible = !node.Visible;
        }

        _refreshTimer -= deltaTime;
        if (_refreshTimer > 0f) return;
        _refreshTimer = 0.25f;

        SetLabel(_logicLabel, "Logic", EngineMetrics.LogicTime.TotalMilliseconds);
        SetLabel(_renderLabel, "Render", EngineMetrics.RenderTime.TotalMilliseconds);
    }

    private static void SetLabel(Entity label, string name, double milliseconds)
    {
        if (label == Entity.Null || !label.IsAlive() || !label.Has<WidgetTextComponent>()) return;

        double fps = 1000.0 / Math.Max(milliseconds, 0.0001);
        label.Get<WidgetTextComponent>().Text = $"{name}: {milliseconds:F2} ms ({fps:F0}/s)";
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "Quit")
            _window.RequestClose();
    }
}
