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

    private readonly Dictionary<Entity, (Entity Root, Entity Pane)> _panels = new();
    private readonly List<Entity> _found = new();

    /// <summary>The widget a screen is drawn with, or none.</summary>
    public Entity PanelOf(Entity screen) => _panels.TryGetValue(screen, out var shown) ? shown.Root : Entity.Null;

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Indicators, (Entity e, ref MachineIndicatorComponent i) =>
        {
            if (i.Kind == IndicatorKind.Screen) _found.Add(e);
        });

        foreach (var gone in _panels.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Erase(_panels[gone]);
            _panels.Remove(gone);
        }

        foreach (var screen in _found)
        {
            bool shown = _panels.TryGetValue(screen, out var parts);
            var (root, pane) = parts;
            if (!shown || !root.IsAlive())
            {
                if (shown) Erase(parts);
                root = ScreenPanels.Spawn(this, Proto, Panel);
                if (!root.IsAlive()) continue;
                pane = ScreenPanels.SpawnPane(Proto, root);
                _panels[screen] = (root, pane);
            }
            var indicator = screen.Get<MachineIndicatorComponent>();
            string text = TextOf(in indicator);
            root.Get<WidgetTextComponent>().Text = text;
            var (size, glass) = (indicator.Size, new Vector2(indicator.Size.X, indicator.Size.Y));
            var t = screen.Get<TransformComponent>();
            ScreenPanels.Resize(root, glass, text.Length, 1);
            var face = BoardFrame.From(t.Position + Vector3.Transform(new Vector3(0f, 0f, size.Z / 2f), t.Rotation).ToDouble(), t.Rotation);
            ScreenPanels.Move(root, face);
            ScreenPanels.Cover(pane, root, face, glass);
        }
    }

    private void Erase((Entity Root, Entity Pane) shown)
    {
        if (shown.Root.IsAlive()) Proto.DespawnWidget(shown.Root);
        if (shown.Pane != Entity.Null && shown.Pane.IsAlive()) DespawnEntity(shown.Pane);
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
