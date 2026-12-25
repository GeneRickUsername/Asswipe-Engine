using System.Globalization;

namespace Asswipe.Shared.Data.Skills;

public enum TraitKind : byte { Skill, Talent, Attribute }

/// <summary>Learn: have it, at level 1 if not yet had. Set: to the amount. Shift: up or down by the amount.</summary>
public enum TraitChangeMode : byte { Learn, Set, Shift }

/// <summary>One change to what someone is good at, as the <c>skill</c>, <c>talent</c> and <c>attribute</c> commands ask for it.</summary>
public record struct TraitChange(TraitKind Kind, string Name, TraitChangeMode Mode, int Amount = 0)
{
    /// <summary>
    /// Reads "poison resist 3", "Medicine +10" or "Medicine". A signed number shifts and a plain one sets, but an attribute
    /// is always shifted. False without a name, or for an attribute without a number.
    /// </summary>
    public static bool TryParse(TraitKind kind, ReadOnlySpan<string> words, out TraitChange change)
    {
        change = default;
        if (words.Length == 0) return false;
        bool numbered = int.TryParse(words[^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int amount);
        string name = string.Join(' ', words[..^(numbered ? 1 : 0)].ToArray()).Trim();
        if (name.Length == 0 || !numbered && kind == TraitKind.Attribute) return false;
        var mode = !numbered ? TraitChangeMode.Learn
            : kind == TraitKind.Attribute || words[^1][0] is '+' or '-' ? TraitChangeMode.Shift
            : TraitChangeMode.Set;
        change = new TraitChange(kind, name, mode, amount);
        return true;
    }
}
