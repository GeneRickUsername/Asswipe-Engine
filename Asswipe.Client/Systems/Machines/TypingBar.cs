using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.YAML;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Machines;

/// <summary>The bar at the bottom while a device or a machine's keyboard is in use: it takes the player's keyboard and hands on each letter.</summary>
internal sealed class TypingBar(PrototypeManager prototypes, WidgetInteractionSystem interaction)
{
    private const int Backspace = 8, Enter = 13;
    private Entity _root = Entity.Null, _field, _hint;

    public bool IsOpen => _root.IsAlive();
    /// <summary>It has the player's keyboard. Escape takes that away.</summary>
    public bool Typing => IsOpen && interaction.FocusedWidget == _field;
    public TypingBarComponent Words => _root.Get<TypingBarComponent>();

    public void Open()
    {
        Close();
        _root = prototypes.SpawnWidget("TypingBar", layer: 6);
        _field = prototypes.FindWidget(_root, "Typing");
        _hint = prototypes.FindWidget(_root, "Hint");
    }

    public void Close()
    {
        if (!IsOpen) return;
        if (Typing) interaction.Focus(Entity.Null);
        prototypes.DespawnWidget(_root);
        _root = Entity.Null;
    }

    public void Say(string hint) => _hint.Get<WidgetTextComponent>().Text = hint;

    /// <summary>Takes the keyboard, or gives it back.</summary>
    public void Take(bool typing)
    {
        _field.Get<WidgetComponent>().Visible = typing;
        interaction.Focus(typing ? _field : Entity.Null);
    }

    /// <summary>Sends what was typed since the last time.</summary>
    public void Send(CodeQueue to)
    {
        if (!Typing) return;
        ref var typed = ref _field.Get<WidgetTextComponent>();
        if (typed.Text.Length == 0 && Input.IsKeyRepeatingRaw(Key.Backspace)) to.Send(Backspace);
        foreach (char letter in typed.Text) to.Send(letter);
        typed.Text = "";
    }

    /// <summary>Sends Enter, after the letters before it, if it was pressed here.</summary>
    public void Submit(in WidgetTextSubmittedEvent ev, CodeQueue to)
    {
        if (!IsOpen || ev.Widget != _field) return;
        Send(to);
        to.Send(Enter);
    }
}
