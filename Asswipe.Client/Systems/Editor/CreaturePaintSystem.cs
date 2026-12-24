using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The paint panel of the body part editor (<see cref="CreaturePartsSystem"/>): colors and a pattern for the picked part, or for
/// the body and every part that has no paint of its own.
/// </summary>
public sealed class CreaturePaintSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private CreaturePartsSystem _parts = default!;

    private const string Prefix = "paint:", ColorPrefix = "paint:color ";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    private readonly Queue<(string Action, string Text)> _pending = new();
    /// <summary>The swatches color the pattern, not the skin.</summary>
    private bool _onPattern;

    private CreaturePrototype Creature => _parts.Assembly.Creature;
    /// <summary>What the picked part is painted with, its own or the body's.</summary>
    public CreaturePaint? Paint => _parts.Selected?.Paint ?? Creature.Paint;

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue((ev.Action, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Text));
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != CreaturePartsSystem.ScreenId || !_screens.CurrentRoot.IsAlive()) { _pending.Clear(); return; }
        while (_pending.TryDequeue(out var next)) Handle(next.Action, next.Text);
        Show(_screens.CurrentRoot);
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, string text = "")
    {
        if (action.StartsWith(ColorPrefix, StringComparison.Ordinal)) (action, text) = ("paint:color", action[ColorPrefix.Length..]);
        switch (action)
        {
            case "paint:what": _onPattern = !_onPattern; return;
            case "paint:color" when TryColor(text, out var color):
                if (_onPattern) Own().PatternColor = color;
                else Own().Color = color;
                break;
            case "paint:pattern":
                var on = Own();
                on.Pattern = (PaintPattern)(((int)on.Pattern + 1) % Enum.GetValues<PaintPattern>().Length);
                break;
            case "paint:smaller" or "paint:bigger":
                var sized = Own();
                float step = Proto.TryIndex<CreatureEditorRulesPrototype>(CreatureEditorRulesPrototype.DefaultId)?.PatternStep ?? new CreatureEditorRulesPrototype().PatternStep;
                sized.PatternSize = Math.Clamp(sized.PatternSize * (action == "paint:bigger" ? step : 1f / step), PaintCode.LeastSize, PaintCode.MostSize);
                break;
            case "paint:same" when _parts.Selected is { } joint: joint.Paint = null; break;
            case "paint:same": foreach (var part in Creature.Parts) part.Paint = null; break;
            default: return;
        }
        _parts.Touch();
    }

    /// <summary>The paint of what is picked. It starts as what is on it now.</summary>
    private CreaturePaint Own()
    {
        var body = Creature.Paint ??= new CreaturePaint { Color = SkinColor() };
        return _parts.Selected is { } joint ? joint.Paint ??= Asswipe.Shared.Systems.Body.CreatureAuthoring.Clone(body)! : body;
    }

    /// <summary>The color that the skin has without paint.</summary>
    private Vector3 SkinColor()
    {
        var preview = _parts.View.Preview;
        return preview.IsAlive() && preview.Has<MaterialComponent>() && preview.Get<MaterialComponent>().Slots is { } slots && slots.Any() ? slots.First().ColorA : new CreaturePaint().Color;
    }

    /// <summary>Three numbers from 0 to 1.</summary>
    private static bool TryColor(string text, out Vector3 color)
    {
        color = default;
        var fields = text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3) return false;
        for (int i = 0; i < 3; i++)
        {
            if (!float.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float c) || !float.IsFinite(c)) return false;
            color[i] = Math.Clamp(c, 0f, 1f);
        }
        return true;
    }

    private void Show(Entity root)
    {
        var paint = Paint;
        SetText(root, "PaintOnLabel", _parts.Selected is not { } joint ? "The body, and parts without paint" : joint.Paint != null ? $"{joint.Part.Id}: its own paint" : $"{joint.Part.Id}: as the body");
        SetText(root, "PaintWhatButton", _onPattern ? "Colors: pattern" : "Colors: skin");
        SetText(root, "PaintPatternButton", $"Pattern: {(paint?.Pattern ?? PaintPattern.None).ToString().ToLowerInvariant()}");
        SetText(root, "PaintSizeLabel", paint is { Pattern: not PaintPattern.None } ? $"{paint.PatternSize * 100f:0.#} cm apart" : "-");
        SetText(root, "PaintSameButton", _parts.Selected != null ? "Paint it as the body" : "Paint every part like this");
    }

    private void SetText(Entity root, string name, string text)
    {
        var widget = Proto.FindWidget(root, name);
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>() && widget.Get<WidgetTextComponent>().Text != text) widget.Get<WidgetTextComponent>().Text = text;
    }
}
