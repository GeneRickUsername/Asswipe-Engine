namespace Asswipe.Shared.Events.Machines;

/// <summary>Raised on a chip's mind when the number on one of its input pins changed.</summary>
public struct ChipInputEvent
{
    public string Pin;
    public float Value, Previous;

    /// <summary>The number as a code (a key, a button, a page).</summary>
    public readonly int Code => (int)MathF.Round(Value);
}

/// <summary>Raised on a chip's mind when it gets power or loses it. Its outputs are dead by then.</summary>
public struct ChipPowerEvent
{
    public bool On;
}
