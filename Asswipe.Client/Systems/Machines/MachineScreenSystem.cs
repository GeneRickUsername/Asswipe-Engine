using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Writes each machine's status screen (an indicator of kind Screen) on its face, from the same replicated level its lamps read.</summary>
public sealed class MachineScreenSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 12; // after MachineIndicatorSystem has placed the screens

    private const string Panel = "StatusScreenPanel";

    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent, TransformComponent>();

    private readonly Dictionary<Entity, Entity> _panels = new();
    private readonly List<Entity> _found = new();

    /// <summary>The widget a screen is drawn with, or none.</summary>
    public Entity PanelOf(Entity screen) => _panels.GetValueOrDefault(screen, Entity.Null);

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Indicators, (Entity e, ref MachineIndicatorComponent i) =>
        {
            if (i.Kind == IndicatorKind.Screen) _found.Add(e);
        });

        foreach (var gone in _panels.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Proto.DespawnWidget(_panels[gone]);
            _panels.Remove(gone);
        }

        foreach (var screen in _found)
        {
            if (!_panels.TryGetValue(screen, out var root) || !root.IsAlive())
            {
                root = ScreenPanels.Spawn(this, Proto, Panel);
                if (!root.IsAlive()) continue;
                _panels[screen] = root;
            }
            string text = TextOf(screen.Get<MachineIndicatorComponent>());
            root.Get<WidgetTextComponent>().Text = text;
            // The screen is a box: its scale is its width, height and depth, and its face is +Z.
            var t = screen.Get<TransformComponent>();
            ScreenPanels.Resize(root, new Vector2(t.Scale.X, t.Scale.Y), text.Length, 1);
            ScreenPanels.Move(root, BoardFrame.From(t.Position + Vector3.Transform(new Vector3(0f, 0f, t.Scale.Z / 2f), t.Rotation).ToDouble(), t.Rotation));
        }
    }

    private static string TextOf(in MachineIndicatorComponent indicator)
    {
        float level = 0f;
        var machine = indicator.Machine;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<MachineIndicatorStateComponent>())
        {
            var levels = machine.Get<MachineIndicatorStateComponent>().Levels;
            if (levels != null && indicator.Index < levels.Count) level = levels[indicator.Index];
        }
        string text = (level >= indicator.Threshold ? indicator.OnText : indicator.OffText) ?? "";
        return text.Replace("{0}", level.ToString("0.0", CultureInfo.InvariantCulture)).Replace("{0:0}", level.ToString("0", CultureInfo.InvariantCulture));
    }
}
