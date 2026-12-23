namespace Asswipe.Shared.Components.Machines;

/// <summary>A wire between two points on a board: "src:net", "sink:net" (terminals) or "part:id:in:0", "part:id:pw", "part:id:out".</summary>
public sealed class BoardWire
{
    public string A = string.Empty, B = string.Empty;
    /// <summary>That end lies on its pin but is not soldered, so the wire carries nothing. An end on a hook needs no solder.</summary>
    public bool LooseA, LooseB;
}

public enum BoardPartKind : byte { Source, Amplifier, Attenuator, Window, Clamp, Not, And, Or, Comparator, Latch, Actuator, Pulse }

/// <summary>One part on a logic board (a pulse is true for one tick each time its input becomes true). A net is just a name; a net nothing drives reads 0.</summary>
public sealed class BoardPart
{
    /// <summary>Stable name; an <see cref="BoardPartKind.Actuator"/>'s is what gameplay listens for.</summary>
    public string Id = string.Empty;
    public BoardPartKind Kind;
    /// <summary>Input nets. Latch: set, reset. Comparator: a, b (without b it compares with <see cref="Value"/>).</summary>
    public List<string> In = new();
    public string Out = string.Empty;
    /// <summary>Source: its level. Amplifier: gain. Attenuator: ratio. Comparator: the level to reach.</summary>
    public float Value = 1f;
    /// <summary>Window and clamp limits.</summary>
    public float Min;
    public float Max = float.MaxValue;
    /// <summary>An input at or above this is true (gates, latch, actuator).</summary>
    public float Threshold = 1f;
    /// <summary>The level a gate, comparator or latch puts out when true.</summary>
    public float High = 1.2f;
    /// <summary>Net that powers the part: below 1 it outputs nothing and forgets. Empty = needs no power.</summary>
    public string Power = string.Empty;
    /// <summary>Where it sits on the board (column, row); below 0 = wherever there is room.</summary>
    public int X = -1, Y = -1;

    public BoardPart Copy()
    {
        var copy = (BoardPart)MemberwiseClone();
        copy.In = new List<string>(In);
        return copy;
    }
}
