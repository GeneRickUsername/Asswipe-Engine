using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// Drives Options > Controls ("ControlsMenu" screen): one pooled <c>KeybindRow</c> per <see cref="GameAction"/> of the
/// selected category, showing its primary and secondary binding from <see cref="InputActions"/>.
///
/// <para>Clicking a binding listens for the next key or mouse button and rebinds it (any other action of the same
/// context loses that input, and the status line says which). Esc cancels, Backspace or Delete clears the slot. Reset puts
/// one action back to its defaults, "Reset all" all of them. Every change is saved to <see cref="InputActions.ConfigPath"/>
/// at once.</para>
///
/// Main / -55: before UiScreenSystem (-50), so the Escape that cancels listening never also walks back a screen.
/// </summary>
public sealed class ControlsMenuSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;

    public const string ScreenId = "ControlsMenu";
    public const string HelpText = "Click a binding to change it. Esc cancels, Backspace clears.";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55;

    private static readonly Vector4 RowNormal = new(0.11f, 0.11f, 0.12f, 1f);
    private static readonly Vector4 RowChanged = new(0.13f, 0.15f, 0.20f, 1f);
    private static readonly Vector4 TabNormal = new(0.20f, 0.20f, 0.20f, 1f);
    private static readonly Vector4 TabSelected = new(0.16f, 0.30f, 0.20f, 1f);
    private static readonly Vector4 KeyListening = new(0.45f, 0.33f, 0.08f, 1f);
    private static readonly Vector4 LabelNormal = new(0.85f, 0.85f, 0.85f, 1f);
    private static readonly Vector4 LabelChanged = new(0.55f, 0.75f, 1.0f, 1f);

    private Entity _root = Entity.Null;
    private Entity _list = Entity.Null;
    private Entity _status = Entity.Null;
    private Entity _crouchMode = Entity.Null;
    private readonly List<Entity> _rows = new();
    private readonly Queue<(string Action, Entity Widget)> _pending = new();
    private int _shownRevision = -1;

    /// <summary>Selected category tab.</summary>
    public string Category { get; private set; } = "Movement";
    /// <summary>The binding slot waiting for a key, if any.</summary>
    public (GameAction Action, int Slot)? Listening { get; private set; }
    public string Status { get; private set; } = HelpText;

    private int _listenFrames;
    private bool _swallowMouseUntilRelease;

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        if (Listening is { } listen) Listen(listen.Action, listen.Slot);

        while (_pending.Count > 0)
        {
            var (action, widget) = _pending.Dequeue();
            Handle(action, widget);
        }

        if (_shownRevision != InputActions.Revision) Refresh();
    }

    // ---------------------------------------------------------------------------------------------------------
    // Listening for a key
    // ---------------------------------------------------------------------------------------------------------

    private void Listen(GameAction action, int slot)
    {
        // Skip the frame of the click that started listening, so that click's own button isn't the new binding.
        if (_listenFrames++ == 0) return;

        if (Input.IsKeyPressedRaw(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape);
            StopListening("Cancelled.");
            return;
        }
        if (Input.IsKeyPressedRaw(Key.Backspace) || Input.IsKeyPressedRaw(Key.Delete))
        {
            InputActions.Clear(action, slot);
            Save($"{InputActions.Info(action).Label}: {(slot == 0 ? "primary" : "secondary")} cleared.");
            StopListening(null);
            return;
        }
        if (Input.TryGetPressedKeyRaw(out Key key) && key != Key.Unknown)
        {
            Input.ConsumeKeyPress(key);
            Bind(action, slot, InputBinding.Of(key));
            return;
        }
        if (Input.TryGetPressedMouseButton(out MouseButton button) && button != MouseButton.Unknown)
        {
            _swallowMouseUntilRelease = true; // the release must not click whatever is under the cursor
            Bind(action, slot, InputBinding.Of(button));
        }
    }

    /// <summary>Rebinds and saves (also the entry point for tests and the console).</summary>
    public void Bind(GameAction action, int slot, InputBinding binding)
    {
        var taken = InputActions.Rebind(action, slot, binding);
        string msg = $"{binding.DisplayName} is now {InputActions.Info(action).Label}.";
        if (taken.Count > 0) msg += " Taken from: " + string.Join(", ", taken.Select(a => InputActions.Info(a).Label)) + ".";
        var shared = InputActions.SharedWith(action, binding);
        if (shared.Count > 0) msg += " Also used by " + string.Join(", ", shared.Select(a => InputActions.Info(a).Label)) + " (another context).";
        Save(msg);
        StopListening(null);
    }

    private void StopListening(string? status)
    {
        Listening = null;
        _listenFrames = 0;
        if (status != null) Status = status;
        _shownRevision = -1;
    }

    private void Save(string message)
    {
        Status = InputActions.Save() ? message : message + " " + InputActions.LastError;
        _shownRevision = -1;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Clicks
    // ---------------------------------------------------------------------------------------------------------

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (!ev.Action.StartsWith("keys:", StringComparison.Ordinal)) return;
        if (_swallowMouseUntilRelease) { _swallowMouseUntilRelease = false; return; }
        _pending.Enqueue((ev.Action, ev.Widget));
    }

    /// <summary>Applies a <c>keys:*</c> action: <c>tab:&lt;Category&gt;</c>, <c>bind:&lt;Action&gt;:&lt;slot&gt;</c>, <c>reset:&lt;Action&gt;</c>, <c>resetall</c>.</summary>
    public void Handle(string action, Entity widget = default)
    {
        string[] parts = action.Split(':');
        if (parts.Length < 2) return;
        switch (parts[1])
        {
            case "tab" when parts.Length > 2 && InputActions.Categories.Contains(parts[2]):
                Category = parts[2];
                StopListening(HelpText);
                break;

            case "bind" when parts.Length > 3 && Enum.TryParse(parts[2], out GameAction a) && int.TryParse(parts[3], out int slot):
                if (Listening is { } l && l.Action == a && l.Slot == slot) { StopListening("Cancelled."); break; }
                Listening = (a, slot);
                _listenFrames = 0;
                Status = $"Press a key or mouse button for {InputActions.Info(a).Label} ({(slot == 0 ? "primary" : "secondary")}). Esc cancels, Backspace clears.";
                _shownRevision = -1;
                break;

            case "reset" when parts.Length > 2 && Enum.TryParse(parts[2], out GameAction r):
                InputActions.ResetAction(r);
                StopListening(null);
                Save($"{InputActions.Info(r).Label} reset to {InputActions.Describe(r)}.");
                break;

            case "crouchmode":
                InputActions.SetCrouchToggle(!InputActions.CrouchToggle);
                StopListening(null);
                Save(InputActions.CrouchToggle
                    ? $"Crouch mode: Toggle (tap {InputActions.Short(GameAction.Crouch)} to crouch / stand)."
                    : $"Crouch mode: Hold (hold {InputActions.Short(GameAction.Crouch)} to crouch).");
                break;

            case "resetall":
                InputActions.ResetToDefaults();
                StopListening(null);
                Save("All bindings reset to the defaults.");
                break;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // View
    // ---------------------------------------------------------------------------------------------------------

    private void Attach(Entity root)
    {
        _root = root;
        _list = Proto.FindWidget(root, "BindList");
        _status = Proto.FindWidget(root, "StatusLabel");
        _crouchMode = Proto.FindWidget(root, "CrouchModeButton");
        _rows.Clear();
        Listening = null;
        Status = string.IsNullOrEmpty(InputActions.LastError) ? HelpText : InputActions.LastError;
        _shownRevision = -1;
    }

    private void Detach()
    {
        _root = _list = _status = _crouchMode = Entity.Null;
        _rows.Clear();
        Listening = null;
        _shownRevision = -1;
    }

    /// <summary>Actions shown on the current tab.</summary>
    public List<ActionInfo> VisibleActions() => InputActions.All.Where(i => i.Category == Category).ToList();

    /// <summary>The row widgets in use (tests read their texts).</summary>
    public IReadOnlyList<Entity> Rows => _rows;

    private void Refresh()
    {
        _shownRevision = InputActions.Revision;
        var actions = VisibleActions();

        while (_rows.Count < actions.Count && _list.IsAlive())
        {
            Entity row = Proto.SpawnWidget("KeybindRow", parent: _list);
            if (row == Entity.Null) break;
            _rows.Add(row);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            if (!row.IsAlive()) continue;
            bool used = i < actions.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var info = actions[i];
            bool changed = !InputActions.IsDefault(info.Action);
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = info.Action.ToString();
            if (row.Has<WidgetPanelComponent>()) row.Get<WidgetPanelComponent>().Color = changed ? RowChanged : RowNormal;

            var label = Proto.FindWidget(row, "ActionCell");
            SetText(label, info.Label);
            if (label.IsAlive() && label.Has<WidgetTextComponent>()) label.Get<WidgetTextComponent>().Color = changed ? LabelChanged : LabelNormal;

            for (int slot = 0; slot < InputActions.SlotsPerAction; slot++)
            {
                var button = Proto.FindWidget(row, slot == 0 ? "PrimaryButton" : "SecondaryButton");
                bool listening = Listening is { } l && l.Action == info.Action && l.Slot == slot;
                var binding = InputActions.Get(info.Action, slot);
                SetText(button, listening ? "press a key..." : binding.IsNone ? "-" : binding.DisplayName);
                SetAction(button, $"keys:bind:{info.Action}:{slot}");
                if (button.IsAlive() && button.Has<WidgetStateColorsComponent>())
                {
                    ref var c = ref button.Get<WidgetStateColorsComponent>();
                    c.Normal = listening ? KeyListening : TabNormal;
                }
            }
            SetAction(Proto.FindWidget(row, "ResetButton"), $"keys:reset:{info.Action}");
        }

        foreach (string category in InputActions.Categories)
        {
            var tab = Proto.FindWidget(_root, "Tab" + category);
            if (tab.IsAlive() && tab.Has<WidgetStateColorsComponent>())
                tab.Get<WidgetStateColorsComponent>().Normal = category == Category ? TabSelected : TabNormal;
        }

        SetText(_crouchMode, InputActions.CrouchToggle ? "Crouch: Toggle" : "Crouch: Hold");
        SetText(_status, Status);
    }

    private static void SetAction(Entity widget, string action)
    {
        if (!widget.IsAlive()) return;
        if (widget.Has<WidgetClickActionComponent>()) widget.Get<WidgetClickActionComponent>().Action = action;
        else widget.Add(new WidgetClickActionComponent { Action = action });
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
