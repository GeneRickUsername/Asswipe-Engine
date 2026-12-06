using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// The developer console, toggled with the ` (grave accent) key. It is one widget tree ("DevConsole") spawned
/// hidden at startup on layer 1000; its state (open flag, output lines, command history) lives in the root's
/// <see cref="DevConsoleComponent"/>. While open it owns keyboard focus (gameplay keys are blocked through
/// <see cref="Input.IsGameplayBlockedByUi"/>), and the output is drawn into a pool of label widgets with
/// word-wrap and scrollback.
///
/// Commands are registered in <see cref="Commands"/>; the built-in set lives in DevConsoleSystem.Commands.cs.
/// </summary>
public sealed partial class DevConsoleSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private FontManager _fonts = default!;

    public const string PrototypeId = "DevConsole";
    public const int ConsoleLayer = 1000;
    private const int MaxLines = 1000;
    private const int MaxHistory = 100;
    private const string LineFont = "mono";
    private const float LineFontSize = 14f;
    private const float LineHeight = 18f;

    private static readonly Vector4 InputColor = new(0.95f, 0.80f, 0.40f, 1f);
    private static readonly Vector4 OutputColor = new(0.82f, 0.82f, 0.82f, 1f);
    private static readonly Vector4 SuccessColor = new(0.45f, 0.90f, 0.50f, 1f);
    private static readonly Vector4 ErrorColor = new(1.00f, 0.45f, 0.40f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -88; // after interaction (-90), before text input (-85) so ` / Esc never reach the field

    public ConsoleCommandRegistry Commands { get; } = new();

    private Entity _root = Entity.Null;
    private Entity _output = Entity.Null;
    private Entity _input = Entity.Null;
    private readonly List<Entity> _linePool = new();
    private readonly List<(string Text, ConsoleLineKind Kind)> _earlyLines = new();
    private readonly List<(string Text, ConsoleLineKind Kind)> _wrapped = new();

    private int _scroll;          // wrapped lines scrolled up from the bottom
    private int _wrapColumns;     // columns the current _wrapped list was built for
    private bool _restoreCursorLock;
    private bool _commandsRegistered;

    public bool IsOpen => _root.IsAlive() && _root.Get<DevConsoleComponent>().Open;

    public override void Update(float deltaTime)
    {
        if (!_commandsRegistered)
        {
            RegisterBuiltInCommands();
            _commandsRegistered = true;
        }

        if (!_root.IsAlive() && !Spawn()) return;

        bool toggle = Input.IsKeyPressedRaw(Key.GraveAccent);
        if (toggle) SetOpen(!IsOpen);
        else if (IsOpen && Input.IsKeyPressedRaw(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape);
            SetOpen(false);
        }

        if (!IsOpen) return;

        // Keep typing going to the console unless the user deliberately focused another text field.
        Entity focused = _interaction.FocusedWidget;
        if (!focused.IsAlive() || !focused.Has<WidgetTextInputComponent>())
            _interaction.Focus(_input);

        HandleScrollKeys();
        Redraw();
    }

    /// <summary>
    /// History / completion keys. Called by <see cref="DevConsoleEditingSystem"/> after WidgetTextInputSystem has
    /// applied this frame's typed characters, so Tab completes what is actually in the field.
    /// </summary>
    internal void UpdateEditing()
    {
        if (IsOpen && _input.IsAlive() && _interaction.FocusedWidget == _input)
            HandleEditingKeys();
    }

    // =========================================================================
    // PUBLIC API
    // =========================================================================

    public void Print(string text, ConsoleLineKind kind = ConsoleLineKind.Output)
    {
        foreach (string line in (text ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
        {
            if (!_root.IsAlive())
            {
                _earlyLines.Add((line, kind));
                continue;
            }

            ref var console = ref _root.Get<DevConsoleComponent>();
            console.Lines.Add((line, kind));
            if (console.Lines.Count > MaxLines)
                console.Lines.RemoveRange(0, console.Lines.Count - MaxLines);
            console.Dirty = true;
        }
    }

    public void SetOpen(bool open)
    {
        if (!_root.IsAlive()) return;

        ref var console = ref _root.Get<DevConsoleComponent>();
        if (console.Open == open) return;

        console.Open = open;
        console.Dirty = true;
        _root.Get<WidgetComponent>().Visible = open;
        _scroll = 0;

        if (open)
        {
            // Give the user a pointer; remember to hand mouse-look back when closing.
            _restoreCursorLock = Input.CursorMode == EngineCursorMode.Raw;
            if (_restoreCursorLock) Input.SetCursorMode(EngineCursorMode.Normal);
            _interaction.Focus(_input);
        }
        else
        {
            if (WidgetTree.GetRoot(_interaction.FocusedWidget) == _root || !_interaction.FocusedWidget.IsAlive())
                _interaction.Focus(Entity.Null);

            Input.IsKeyboardCapturedByUi = false;
            if (_restoreCursorLock) Input.SetCursorMode(EngineCursorMode.Raw);
            _restoreCursorLock = false;
        }
    }

    /// <summary>Runs a command line as if typed (also used by tests and autoexec-style callers).</summary>
    public void Execute(string line)
    {
        line = line.Trim();
        if (line.Length == 0) return;

        Print("> " + line, ConsoleLineKind.Input);
        AddHistory(line);

        var tokens = ConsoleCommandRegistry.Tokenize(line);
        if (tokens.Count == 0) return;

        if (!Commands.TryGet(tokens[0], out var command))
        {
            Print($"Unknown command '{tokens[0]}'. Type 'help' for a list.", ConsoleLineKind.Error);
            return;
        }

        var context = new ConsoleContext(line, tokens.Skip(1).ToArray(), Print);
        try
        {
            command.Execute(context);
        }
        catch (Exception ex)
        {
            Print($"{command.Name} failed: {ex.Message}", ConsoleLineKind.Error);
            LogError($"Console command '{line}' threw: {ex}");
        }
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action == "console:submit")
            Execute(ev.Text);
    }

    // =========================================================================
    // INTERNALS
    // =========================================================================

    private bool Spawn()
    {
        _root = Proto.SpawnWidget(PrototypeId, layer: ConsoleLayer);
        if (_root == Entity.Null) return false;

        if (!_root.Has<DevConsoleComponent>())
            _root.Add(new DevConsoleComponent());

        _output = Proto.FindWidget(_root, "Output");
        _input = Proto.FindWidget(_root, "Input");
        _linePool.Clear();
        _root.Get<WidgetComponent>().Visible = false;
        _root.Get<DevConsoleComponent>().Open = false;

        Print("Asswipe Engine developer console. Type 'help' for commands.", ConsoleLineKind.Success);
        foreach (var (text, kind) in _earlyLines)
            Print(text, kind);
        _earlyLines.Clear();
        return true;
    }

    private void AddHistory(string line)
    {
        if (!_root.IsAlive()) return;

        ref var console = ref _root.Get<DevConsoleComponent>();
        if (console.History.Count == 0 || console.History[^1] != line)
            console.History.Add(line);
        if (console.History.Count > MaxHistory)
            console.History.RemoveAt(0);
        console.HistoryCursor = console.History.Count;
    }

    private void HandleEditingKeys()
    {
        ref var console = ref _root.Get<DevConsoleComponent>();
        ref var text = ref _input.Get<WidgetTextComponent>();

        if (Input.IsKeyRepeatingRaw(Key.Up) && console.History.Count > 0)
        {
            console.HistoryCursor = Math.Max(0, console.HistoryCursor - 1);
            text.Text = console.History[console.HistoryCursor];
        }
        else if (Input.IsKeyRepeatingRaw(Key.Down) && console.History.Count > 0)
        {
            console.HistoryCursor = Math.Min(console.History.Count, console.HistoryCursor + 1);
            text.Text = console.HistoryCursor < console.History.Count ? console.History[console.HistoryCursor] : string.Empty;
        }
        else if (Input.IsKeyPressedRaw(Key.Tab))
        {
            Complete(ref text);
        }
    }

    private void Complete(ref WidgetTextComponent text)
    {
        string current = text.Text ?? string.Empty;
        if (current.Contains(' ')) return; // only command names are completed

        var matches = Commands.Complete(current);
        if (matches.Count == 1)
        {
            text.Text = matches[0] + " ";
        }
        else if (matches.Count > 1)
        {
            string common = matches.Aggregate((a, b) =>
            {
                int n = 0;
                while (n < a.Length && n < b.Length && char.ToLowerInvariant(a[n]) == char.ToLowerInvariant(b[n])) n++;
                return a[..n];
            });

            if (common.Length > current.Length) text.Text = common;
            Print(string.Join("  ", matches));
        }
    }

    private void HandleScrollKeys()
    {
        int page = Math.Max(1, _linePool.Count - 2);
        int before = _scroll;

        if (Input.IsKeyRepeatingRaw(Key.PageUp)) _scroll += page;
        if (Input.IsKeyRepeatingRaw(Key.PageDown)) _scroll -= page;
        if (Input.IsKeyPressedRaw(Key.End)) _scroll = 0;

        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && _root.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            _scroll += (int)MathF.Round(wheel) * 3;

        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _wrapped.Count - _linePool.Count));
        if (_scroll != before)
            _root.Get<DevConsoleComponent>().Dirty = true;
    }

    private void Redraw()
    {
        if (!_output.IsAlive()) return;

        ref var console = ref _root.Get<DevConsoleComponent>();
        var outputRect = _output.Get<WidgetRectComponent>();

        int columns = ComputeColumns(outputRect.ComputedSize.X);
        if (!console.Dirty && columns == _wrapColumns) return;
        console.Dirty = false;

        // Line pool sized to the output area.
        float height = outputRect.Size.Y > 0 ? outputRect.Size.Y : outputRect.ComputedSize.Y;
        int poolSize = Math.Max(1, (int)(height / LineHeight));
        while (_linePool.Count < poolSize)
        {
            Entity line = Proto.SpawnWidget("ConsoleLine", parent: _output);
            if (line == Entity.Null) break;
            _linePool.Add(line);
        }

        // Re-wrap everything (cheap: at most MaxLines short strings, only when something changed).
        _wrapColumns = columns;
        _wrapped.Clear();
        foreach (var (text, kind) in console.Lines)
            Wrap(text, kind, columns, _wrapped);

        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _wrapped.Count - _linePool.Count));
        int end = _wrapped.Count - _scroll;
        int start = Math.Max(0, end - _linePool.Count);
        int count = end - start;

        // Fill from the bottom: the output layout aligns visible lines to the end (bottom).
        for (int i = 0; i < _linePool.Count; i++)
        {
            Entity label = _linePool[i];
            int slot = i - (_linePool.Count - count);
            bool used = slot >= 0;
            label.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var (text, kind) = _wrapped[start + slot];
            ref var widgetText = ref label.Get<WidgetTextComponent>();
            widgetText.Text = text;
            widgetText.Color = kind switch
            {
                ConsoleLineKind.Input => InputColor,
                ConsoleLineKind.Success => SuccessColor,
                ConsoleLineKind.Error => ErrorColor,
                _ => OutputColor
            };
        }
    }

    private int ComputeColumns(float width)
    {
        if (width <= 0f) return 160;
        float charWidth = _fonts.MeasureString(LineFont, LineFontSize, "MMMMMMMMMM").X / 10f;
        return Math.Max(20, (int)((width - 4f) / Math.Max(1f, charWidth)));
    }

    private static void Wrap(string text, ConsoleLineKind kind, int columns, List<(string, ConsoleLineKind)> output)
    {
        if (text.Length <= columns)
        {
            output.Add((text, kind));
            return;
        }

        int index = 0;
        while (index < text.Length)
        {
            int length = Math.Min(columns, text.Length - index);
            if (index + length < text.Length)
            {
                int space = text.LastIndexOf(' ', index + length - 1, length);
                if (space > index + columns / 2) length = space - index + 1;
            }

            output.Add((index == 0 ? text.Substring(index, length) : "  " + text.Substring(index, length).TrimStart(), kind));
            index += length;
        }
    }
}

/// <summary>Runs the console's history/completion keys after text input (see <see cref="DevConsoleSystem.UpdateEditing"/>).</summary>
public sealed class DevConsoleEditingSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -84; // right after WidgetTextInputSystem (-85)

    public override void Update(float deltaTime) => _console.UpdateEditing();
}
