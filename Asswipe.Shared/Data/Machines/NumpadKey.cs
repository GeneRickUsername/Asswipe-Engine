namespace Asswipe.Shared.Data.Machines;

/// <summary>A key of a numpad: what is written on it, and the number it sends (a keyboard's code for the same key).</summary>
public sealed class NumpadKey
{
    public string Label = string.Empty;
    public int Code;
}
