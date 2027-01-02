using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Systems.UI;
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
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    private const string Prefix = "paint:", FurPrefix = "fur:", Unit = " cm apart", ColorPrefix = "paint:color ";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();
    private EditorDropdowns? _drops;
    private Entity _root = Entity.Null;
    /// <summary>The swatches color the pattern, not the skin.</summary>
    private bool _onPattern;

    private CreaturePrototype Creature => _parts.Assembly.Creature;
    /// <summary>What the picked part is painted with, its own or the body's.</summary>
    public CreaturePaint? Paint => _parts.Selected?.Paint ?? Creature.Paint;
    /// <summary>What fur the picked part wears, its own or the body's.</summary>
    public CreatureFur? Fur => _parts.Selected?.Fur ?? Creature.Fur;

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal) || ev.Action.StartsWith(FurPrefix, StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal) || ev.Action.StartsWith(FurPrefix, StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != CreaturePartsSystem.ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) _drops?.Detach();
            _root = Entity.Null;
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);
        while (_pending.TryDequeue(out var next)) Handle(next.Action, next.Text, next.Widget);
        Show(_root);
        _drops!.Sync();
    }

    private void Attach(Entity root)
    {
        _root = root;
        if (_drops == null)
        {
            _drops = new EditorDropdowns(Proto, _interaction, "paint");
            _drops.Add("pattern", "PaintPatternButton", Enum.GetNames<PaintPattern>, () => (int)(Paint?.Pattern ?? PaintPattern.None), i => SetPattern((PaintPattern)i));
        }
        _drops.Attach(root);
    }

    public void SetPattern(PaintPattern pattern)
    {
        Own().Pattern = pattern;
        _parts.Touch();
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, string text = "", Entity widget = default)
    {
        if (_drops != null && _drops.TryHandle(action, widget, text)) return;
        if (action.StartsWith(ColorPrefix, StringComparison.Ordinal)) (action, text) = ("paint:color", action[ColorPrefix.Length..]);
        switch (action)
        {
            case "paint:what": _onPattern = !_onPattern; return;
            case "paint:color" when TryColor(text, out var color):
                if (_onPattern) Own().PatternColor = color;
                else Own().Color = color;
                break;
            case "paint:size-set":
                // In centimetres.
                if (!float.TryParse(text.Replace(Unit, string.Empty).Replace("cm", string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float cm) || !float.IsFinite(cm)) return;
                Own().PatternSize = Math.Clamp(cm / 100f, PaintCode.LeastSize, PaintCode.MostSize);
                break;
            case "paint:same" when _parts.Selected is { } joint: joint.Paint = null; break;
            case "paint:same": foreach (var part in Creature.Parts) part.Paint = null; break;
            case "fur:preset":
            {
                var next = (FurPreset)(((int)(Fur?.GuessPreset() ?? FurPreset.None) + 1) % 5);
                var coat = CreatureFur.FromPreset(next);
                if (_parts.Selected is { } joint) joint.Fur = coat ?? new CreatureFur { Length = 0f };
                else Creature.Fur = coat;
                break;
            }
            case "fur:length-set":
            {
                if (!float.TryParse(text.Replace("cm", string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float lenCm) || !float.IsFinite(lenCm)) return;
                OwnFur().Length = Math.Clamp(lenCm / 100f, 0f, 0.075f);
                break;
            }
            case "fur:clump-set":
            {
                if (!float.TryParse(text.Replace("%", string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct) || !float.IsFinite(pct)) return;
                OwnFur().Clumpiness = Math.Clamp(pct / 100f, 0f, 1f);
                break;
            }
            case "fur:brush":
                _parts.FurBrushMode = (_parts.FurBrushMode + 1) % 3;
                return;
            case "fur:clear-brushes":
                Creature.FurBrushes.Clear();
                break;
            case "fur:hair":
            {
                var next = (HairCardPreset)(((int)(Creature.Hair?.Preset ?? HairCardPreset.None) + 1) % 8);
                Creature.Hair = CreatureHair.FromPreset(next);
                break;
            }
            case "fur:same" when _parts.Selected is { } joint: joint.Fur = null; break;
            case "fur:same": foreach (var part in Creature.Parts) part.Fur = null; break;
            default: return;
        }
        _parts.Touch();
    }

    private CreatureFur OwnFur()
    {
        var body = Creature.Fur ??= CreatureFur.FromPreset(FurPreset.Plush)!;
        return _parts.Selected is { } joint
            ? joint.Fur ??= Asswipe.Shared.Systems.Body.CreatureAuthoring.Clone(body)!
            : body;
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
        SetText(root, "PaintPatternButton", $"Pattern: {paint?.Pattern ?? PaintPattern.None}");
        if (Proto.FindWidget(root, "PaintSizeInput") != _interaction.FocusedWidget)
            SetText(root, "PaintSizeInput", paint is { Pattern: not PaintPattern.None } ? (paint.PatternSize * 100f).ToString("0.#", CultureInfo.InvariantCulture) + Unit : string.Empty);
        SetText(root, "PaintSameButton", _parts.Selected != null ? "Paint it as the body" : "Paint every part like this");

        var fur = Fur;
        var preset = fur?.GuessPreset() ?? FurPreset.None;
        SetText(root, "FurPresetButton", $"Fur: {preset}");
        var hairPreset = Creature.Hair?.Preset ?? HairCardPreset.None;
        SetText(root, "HairPresetButton", $"Hair: {hairPreset}");
        if (Proto.FindWidget(root, "FurLengthInput") != _interaction.FocusedWidget)
            SetText(root, "FurLengthInput", fur is { Active: true } ? (fur.Length * 100f).ToString("0.#", CultureInfo.InvariantCulture) + " cm" : "0 cm");
        if (Proto.FindWidget(root, "FurClumpInput") != _interaction.FocusedWidget)
            SetText(root, "FurClumpInput", fur is { Active: true } ? MathF.Round(fur.Clumpiness * 100f).ToString("0", CultureInfo.InvariantCulture) + "%" : string.Empty);
        string brushLabel = _parts.FurBrushMode switch { 1 => "Fur brush: Grow (LMB)", 2 => "Fur brush: Trim (LMB)", _ => "Fur brush: Off" };
        SetText(root, "FurBrushButton", brushLabel);
    }

    private void SetText(Entity root, string name, string text)
    {
        var widget = Proto.FindWidget(root, name);
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>() && widget.Get<WidgetTextComponent>().Text != text) widget.Get<WidgetTextComponent>().Text = text;
    }
}
