using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Keyboards on machines (<see cref="KeyboardComponent"/>): clicking one gives it the player's keyboard until it is clicked
/// again, Escape is pressed, or the player steps away. Also draws their keys. Offline only, like boards.
/// </summary>
public sealed class KeyboardSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 46; // like the screens

    private const string Panel = "KeyboardPanel";
    private const int Columns = 19, Rows = 3;

    private static readonly QueryDescription Keyboards = new QueryDescription().WithAll<KeyboardComponent, MachineControlComponent, TransformComponent>().WithNone<NumpadComponent>();
    private readonly Dictionary<Entity, Entity> _panels = new();
    private readonly List<Entity> _found = new();
    private TypingBar? _bar;

    /// <summary>The keyboard that is typed on, or none.</summary>
    public Entity Used { get; private set; } = Entity.Null;

    [Event]
    public void OnPressed(Entity<KeyboardComponent> keyboard, ref ControlPressedEvent ev)
    {
        if (_network.IsConnected || !keyboard.Owner.Has<MachineControlComponent>() || keyboard.Owner.Has<NumpadComponent>()) return;
        if (Used == keyboard.Owner) Stop();
        else if (AtHand(keyboard.Owner)) Start(keyboard.Owner);
    }

    [Event]
    public void OnEnter(ref WidgetTextSubmittedEvent ev)
    {
        if (Used != Entity.Null && Used.IsAlive()) _bar?.Submit(in ev, Used.Get<KeyboardComponent>().Typed);
    }

    /// <summary>The local player is at the keyboard's machine.</summary>
    private bool AtHand(Entity keyboard)
    {
        var player = LocalOperator.Find(Core.World);
        var machine = keyboard.Get<MachineControlComponent>().Machine;
        return player != Entity.Null && machine != Entity.Null && player.Get<MachineOperatorComponent>().Machine == machine;
    }

    private void Start(Entity keyboard)
    {
        Used = keyboard;
        _bar ??= new TypingBar(Proto, _interaction);
        _bar.Open();
        _bar.Say(_bar.Words.KeyboardHint);
        _bar.Take(true);
    }

    private void Stop()
    {
        Used = Entity.Null;
        _bar?.Close();
    }

    public override void Update(float deltaTime)
    {
        if (Used != Entity.Null)
        {
            if (_bar is not { Typing: true } || !Used.IsAlive() || !AtHand(Used)) Stop();
            else _bar.Send(Used.Get<KeyboardComponent>().Typed);
        }
        Draw();
    }

    private void Draw()
    {
        _found.Clear();
        Core.World.Query(in Keyboards, (Entity e) => _found.Add(e));
        foreach (var gone in _panels.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Proto.DespawnWidget(_panels[gone]);
            _panels.Remove(gone);
        }
        foreach (var e in _found)
        {
            if (!_panels.TryGetValue(e, out var root) || !root.IsAlive())
            {
                root = ScreenPanels.Spawn(this, Proto, Panel);
                if (!root.IsAlive()) continue;
                _panels[e] = root;
                ScreenPanels.Resize(root, e.Get<KeyboardComponent>().Size, Columns, Rows);
            }
            // Its box is as wide, high and deep as its scale, and faces +Z.
            var t = e.Get<TransformComponent>();
            ScreenPanels.Move(root, BoardFrame.From(t.Position + Vector3.Transform(new Vector3(0f, 0f, t.Scale.Z / 2f), t.Rotation).ToDouble(), t.Rotation));
        }
    }
}
