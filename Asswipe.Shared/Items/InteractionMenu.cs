namespace Asswipe.Shared.Items;

/// <summary>One line of the item menu (hold Alt): draw an item, or stow what is in hand.</summary>
public readonly record struct InteractionEntry(int Key, int Target, string Text);

/// <summary>
/// The Alt item menu's contents, from what the character carries. The menu is a pure list so it can be tested: the client
/// shows it while Alt is held and the number keys pick from it (<see cref="InteractionEntry.Target"/> is the loadout slot to
/// swap to, -1 to stow what is in hand).
/// </summary>
public static class InteractionMenu
{
    public const int MaxEntries = 5;

    /// <summary>Entries for the carried items (name and seconds to draw), the one in hand (or -1) first marked as stowable.</summary>
    public static List<InteractionEntry> Build(IReadOnlyList<(string Name, float Seconds)> carried, int inHand)
    {
        var entries = new List<InteractionEntry>();
        for (int i = 0; i < carried.Count && i < MaxEntries; i++)
        {
            var (name, seconds) = carried[i];
            entries.Add(i == inHand
                ? new InteractionEntry(i + 1, -1, $"Stow {name} ({seconds:0.0} s)")
                : new InteractionEntry(i + 1, i, $"Draw {name} ({seconds:0.0} s)"));
        }
        if (inHand >= 0) entries.Add(new InteractionEntry(0, -1, "Stow what is in hand"));
        return entries;
    }

    /// <summary>The slot to swap to when <paramref name="key"/> is pressed, or null when it picks nothing.</summary>
    public static int? Pick(IReadOnlyList<InteractionEntry> entries, int key)
    {
        foreach (var e in entries) if (e.Key == key) return e.Target;
        return null;
    }
}
