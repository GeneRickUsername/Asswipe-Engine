namespace Asswipe.Shared.Components.UI;

/// <summary>
/// A bar that is pressed or dragged to pick a number (needs WidgetInteractable). Its child named <see cref="FillName"/>
/// shows how far along it is. Moving it sends a <see cref="WidgetSliderEvent"/>.
/// </summary>
public struct WidgetSliderComponent : IComponent
{
    public const string FillName = "Fill";

    public string Action = string.Empty;
    public float Min;
    public float Max = 1f;
    /// <summary>Values are multiples of this; 0 for any.</summary>
    public float Step;
    public float Value;

    [YamlDotNet.Serialization.YamlIgnore] public bool IsSliding;

    public WidgetSliderComponent() { }

    /// <summary>How far along <see cref="Value"/> is, 0 to 1.</summary>
    public readonly float Fraction => Max > Min ? Math.Clamp((Value - Min) / (Max - Min), 0f, 1f) : 0f;

    /// <summary>The value this far along (0 to 1), on a step.</summary>
    public readonly float ValueAt(float fraction)
    {
        float value = Min + Math.Clamp(fraction, 0f, 1f) * (Max - Min);
        if (Step > 0f) value = Min + MathF.Round((value - Min) / Step) * Step;
        return Math.Clamp(value, Min, Max);
    }
}
