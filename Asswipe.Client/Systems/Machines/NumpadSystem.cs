using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Services;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Numpads on machines (<see cref="NumpadComponent"/>): sends the key under the operator's cursor, and draws the keys. Offline only, like boards.</summary>
public sealed class NumpadSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 46; // like the screens

    private const string Panel = "NumpadPanel", Row = "NumpadRow", Key = "NumpadKey";

    private static readonly QueryDescription Numpads = new QueryDescription().WithAll<NumpadComponent, KeyboardComponent, MachineControlComponent, TransformComponent>();
    private readonly Dictionary<Entity, (Entity Root, List<Entity> Rows, List<Entity> Keys)> _drawings = new();
    private readonly List<Entity> _found = new();

    [Event]
    public void OnPressed(Entity<NumpadComponent> numpad, ref ControlPressedEvent ev)
    {
        if (_network.IsConnected || !numpad.Owner.Has<KeyboardComponent>() || !numpad.Owner.Has<MachineControlComponent>()) return;
        if (PointedAt(numpad.Owner) is >= 0 and var key) numpad.Owner.Get<KeyboardComponent>().Typed.Send(numpad.Owner.Get<NumpadComponent>().Keys[key].Code);
    }

    /// <summary>The key the cursor of whoever is at its machine is on, or -1.</summary>
    private static int PointedAt(Entity numpad)
    {
        var control = numpad.Get<MachineControlComponent>();
        var machine = control.Machine;
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>()) return -1;
        var who = machine.Get<MachineComponent>().Operator;
        if (who == Entity.Null || !who.IsAlive() || !who.Has<MachineOperatorComponent>()) return -1;
        var middle = MachineCursor.PanelPoint(machine.Get<TransformComponent>(), machine.Get<MachineComponent>(), control.Pivot);
        return numpad.Get<NumpadComponent>().KeyAt(who.Get<MachineOperatorComponent>().Cursor - middle, numpad.Get<KeyboardComponent>().Size);
    }

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Numpads, (Entity e) => _found.Add(e));
        foreach (var gone in _drawings.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Proto.DespawnWidget(_drawings[gone].Root);
            _drawings.Remove(gone);
        }
        foreach (var e in _found) Draw(e);
    }

    private void Draw(Entity e)
    {
        var numpad = e.Get<NumpadComponent>();
        if (numpad.Keys.Count == 0) return;
        if (!_drawings.TryGetValue(e, out var drawing) || !drawing.Root.IsAlive())
        {
            var root = ScreenPanels.Spawn(this, Proto, Panel);
            if (!root.IsAlive()) return;
            _drawings[e] = drawing = (root, new(), new());
            ScreenPanels.Resize(root, e.Get<KeyboardComponent>().Size, numpad.Columns, numpad.Rows);
            for (int i = 0; i < numpad.Rows; i++) drawing.Rows.Add(Proto.SpawnWidget(Row, parent: root));
            for (int i = 0; i < numpad.Keys.Count; i++) drawing.Keys.Add(Proto.SpawnWidget(Key, parent: drawing.Rows[i / numpad.Columns]));
        }

        // Keys share the face evenly, which is also how a cursor finds the one it is on.
        var look = drawing.Root.Get<ScreenPanelComponent>();
        var size = drawing.Root.Get<WorldPanelComponent>().Pixels / new Vector2(numpad.Columns, numpad.Rows);
        int pointed = PointedAt(e);
        foreach (var row in drawing.Rows) row.Get<WidgetRectComponent>().Size = size with { X = 0f };
        for (int i = 0; i < drawing.Keys.Count; i++)
        {
            var key = drawing.Keys[i];
            key.Get<WidgetRectComponent>().Size = size;
            key.Get<WidgetPanelComponent>().Color = i == pointed ? look.PointedBack : look.ButtonBack;
            ref var text = ref key.Get<WidgetTextComponent>();
            (text.Text, text.Color) = (numpad.Keys[i].Label, i == pointed ? look.PointedColor : look.TextColor);
        }
        // Its model is as deep as twice the way from its middle to where the hand goes, and faces +Z.
        var t = e.Get<TransformComponent>();
        var control = e.Get<MachineControlComponent>();
        ScreenPanels.Move(drawing.Root, BoardFrame.From(t.Position + Vector3.Transform(new Vector3(0f, 0f, Vector3.Distance(control.Pivot, control.Handle)), t.Rotation).ToDouble(), t.Rotation));
    }
}
