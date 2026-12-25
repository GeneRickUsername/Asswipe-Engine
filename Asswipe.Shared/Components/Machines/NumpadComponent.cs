using System.Numerics;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// Beside a <see cref="KeyboardComponent"/> (<c>- type: Numpad</c>): it has a few keys that are pressed one at a time with the
/// hand, instead of taking the player's keyboard. They send the same codes, so a chip can't tell the two apart.
/// </summary>
[NotReplicated]
public struct NumpadComponent : IComponent
{
    public int Columns = 3;
    /// <summary>Row by row from the top left.</summary>
    public List<NumpadKey> Keys = new();

    public NumpadComponent() { }

    public readonly int Rows => (Keys.Count + Math.Max(1, Columns) - 1) / Math.Max(1, Columns);

    /// <summary>The key at a place on it (m from its middle, right and up), or -1.</summary>
    public readonly int KeyAt(Vector2 at, Vector2 size)
    {
        if (MathF.Abs(at.X) >= size.X / 2f || MathF.Abs(at.Y) >= size.Y / 2f) return -1;
        int column = (int)((at.X / size.X + 0.5f) * Columns), row = (int)((0.5f - at.Y / size.Y) * Rows);
        int key = row * Columns + column;
        return key < Keys.Count ? key : -1;
    }
}
