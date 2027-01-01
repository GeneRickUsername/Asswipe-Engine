using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Routes GLFW char/key input into the focused <see cref="WidgetTextInputComponent"/>. While a text field is
/// focused, <see cref="Input.IsKeyboardCapturedByUi"/> is set so gameplay key queries return false.
/// Enter raises <see cref="WidgetTextSubmittedEvent"/>; Escape drops focus.
/// </summary>
public sealed class WidgetTextInputSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -85; // after WidgetInteractionSystem has resolved focus

    private Entity _lastFocused = Entity.Null;
    /// <summary>What the focused field held when it was last submitted, or got the focus.</summary>
    private string _committed = string.Empty;

    public override void Update(float deltaTime)
    {
        Entity focused = _interaction.FocusedWidget;

        if (focused != _lastFocused)
        {
            if (_lastFocused.IsAlive() && _lastFocused.Has<WidgetTextInputComponent>())
            {
                _lastFocused.Get<WidgetTextInputComponent>().AllSelected = false;
                CommitLeft(_lastFocused);
            }

            if (focused.IsAlive() && focused.Has<WidgetTextInputComponent>())
            {
                ref var gained = ref focused.Get<WidgetTextInputComponent>();
                gained.AllSelected = gained.SelectAllOnFocus;
                _committed = TextOf(focused);
            }

            _lastFocused = focused;
        }

        bool editing = focused != Entity.Null && focused.IsAlive()
                       && focused.Has<WidgetTextInputComponent>() && focused.Has<WidgetTextComponent>()
                       && WidgetTree.IsVisible(focused);

        Input.IsKeyboardCapturedByUi = editing;
        if (!editing) return;

        ref var field = ref focused.Get<WidgetTextInputComponent>();
        ref var text = ref focused.Get<WidgetTextComponent>();
        field.CaretBlink += deltaTime;

        string value = text.Text ?? string.Empty;
        bool changed = false;
        bool ctrl = Input.IsKeyDownRaw(Key.ControlLeft) || Input.IsKeyDownRaw(Key.ControlRight);

        if (ctrl && Input.IsKeyPressedRaw(Key.A))
            field.AllSelected = value.Length > 0;

        foreach (char c in Input.TypedCharacters)
        {
            if (char.IsControl(c)) continue;
            if (field.AllSelected)
            {
                value = string.Empty;
                field.AllSelected = false;
            }
            if (!string.IsNullOrEmpty(field.BlockedCharacters) && field.BlockedCharacters.Contains(c)) continue;
            if (field.MaxLength > 0 && value.Length >= field.MaxLength) break;
            value += c;
            changed = true;
        }

        if (value.Length > 0 && (Input.IsKeyRepeatingRaw(Key.Backspace) || (field.AllSelected && Input.IsKeyPressedRaw(Key.Delete))))
        {
            value = field.AllSelected ? string.Empty : ctrl ? DeleteWord(value) : value[..^1];
            field.AllSelected = false;
            changed = true;
        }

        if (changed)
        {
            text.Text = value;
            field.CaretBlink = 0f;
        }

        if (Input.IsKeyPressedRaw(Key.Enter) || Input.IsKeyPressedRaw(Key.KeypadEnter))
        {
            field.AllSelected = false;
            var ev = new WidgetTextSubmittedEvent(focused, field.Action, value);
            if (field.ClearOnSubmit)
                text.Text = string.Empty;
            bool done = field.CommitOnBlur;
            _committed = value;

            EventBus.Send(ref ev);
            if (!done) return;
            _lastFocused = Entity.Null;
            _interaction.Focus(Entity.Null);
            Input.ConsumeKeyPress(Key.Enter);
            Input.ConsumeKeyPress(Key.KeypadEnter);
        }
        else if (Input.IsKeyPressedRaw(Key.Escape))
        {
            if (field.CommitOnBlur)
            {
                text.Text = _committed;
                _lastFocused = Entity.Null;
            }
            _interaction.Focus(Entity.Null);
            Input.IsKeyboardCapturedByUi = false;
            Input.ConsumeKeyPress(Key.Escape); // so screens don't also treat it as "back"
        }
    }

    /// <summary>Submits what was typed in a field that the user clicked away from.</summary>
    private void CommitLeft(Entity widget)
    {
        var field = widget.Get<WidgetTextInputComponent>();
        string typed = TextOf(widget);
        if (!field.CommitOnBlur || typed == _committed) return;
        var ev = new WidgetTextSubmittedEvent(widget, field.Action, typed);
        EventBus.Send(ref ev);
    }

    private static string TextOf(Entity widget) => widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private static string DeleteWord(string value)
    {
        int end = value.Length;
        while (end > 0 && value[end - 1] == ' ') end--;
        while (end > 0 && value[end - 1] != ' ') end--;
        return value[..end];
    }
}
