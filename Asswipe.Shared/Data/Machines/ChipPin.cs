namespace Asswipe.Shared.Data.Machines;

public enum ChipPinWay : byte { In, Out, Power }

/// <summary>One pin of a chip: what its code calls it, and which way its number goes.</summary>
public sealed class ChipPin
{
    public string Id = string.Empty;
    public ChipPinWay Way;
}
