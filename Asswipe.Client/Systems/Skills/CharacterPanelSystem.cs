using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Skills;

/// <summary>
/// The character panel (<see cref="GameAction.CharacterPanel"/>, U): one's own attributes, skills, talents, proficiencies and
/// specializations. The game goes on beside it. It only shows, and follows the numbers while it is open. The wheel scrolls it.
/// </summary>
public sealed class CharacterPanelSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -79; // after the widgets know what the mouse is on, before anything else takes Escape

    private const string Panel = "CharacterPanel", Row = "CharacterRow", Close = "character:close";
    private static readonly SheetEntry None = new("None yet", "", "");

    private readonly List<Entity> _rows = new();
    private readonly List<(SheetEntry Entry, bool Title)> _lines = new();
    private Entity _root = Entity.Null, _list, _explained;
    private int _scroll;

    public bool IsOpen => _root.IsAlive();

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action == Close) Show(false);
    }

    public override void Update(float deltaTime)
    {
        var player = _clicks.LocalPlayer();
        if (InputActions.IsPressed(GameAction.CharacterPanel)) Show(!IsOpen);
        else if (IsOpen && !Input.IsGameplayBlockedByUi && Input.IsKeyPressed(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape); // so nothing else takes it as "back"
            Show(false);
        }
        if (!player.IsAlive()) Show(false);
        if (IsOpen) Refresh(player);
    }

    public void Show(bool open)
    {
        if (open == IsOpen) return;
        if (!open)
        {
            Proto.DespawnWidget(_root);
            _rows.Clear();
            return;
        }
        _root = Proto.SpawnWidget(Panel, layer: 6);
        _list = Proto.FindWidget(_root, "List");
        _explained = Proto.FindWidget(_root, "Explained");
        _scroll = 0;
    }

    private void Refresh(Entity player)
    {
        _lines.Clear();
        foreach (var section in CharacterSheet.Of(player, Proto.EnumeratePrototypes<SkillPrototype>()))
        {
            _lines.Add((new(section.Title, "", ""), true));
            foreach (var entry in section.Entries) _lines.Add((entry, false));
            if (section.Entries.Count == 0) _lines.Add((None, false));
        }

        var look = _root.Get<CharacterPanelComponent>();
        if (Input.CursorMode != EngineCursorMode.Raw && _root.Get<WidgetRectComponent>().Contains(Input.MousePosition)) _scroll -= Math.Sign(Input.ScrollDelta.Y);
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _lines.Count - look.Rows));
        int shown = Math.Min(look.Rows, _lines.Count);
        while (_rows.Count < shown) _rows.Add(Proto.SpawnWidget(Row, parent: _list));

        string explained = string.Format(_lines.Count > look.Rows ? look.ScrollHint : look.Hint, InputActions.Short(GameAction.Interact));
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            row.Get<WidgetComponent>().Visible = i < shown;
            if (i >= shown) continue;
            var (entry, title) = _lines[_scroll + i];
            Write(row, "Name", entry.Name, title ? look.TitleColor : entry == None ? look.DimColor : look.TextColor);
            Write(row, "Value", entry.Value, look.TextColor);
            if (entry.Explained.Length > 0 && row.Get<WidgetInteractableComponent>().IsHovered) explained = entry.Explained;
        }
        _explained.Get<WidgetTextComponent>().Text = explained;
    }

    private void Write(Entity row, string name, string text, Vector4 color)
    {
        ref var shown = ref Proto.FindWidget(row, name).Get<WidgetTextComponent>();
        shown.Text = text;
        shown.Color = color;
    }
}
