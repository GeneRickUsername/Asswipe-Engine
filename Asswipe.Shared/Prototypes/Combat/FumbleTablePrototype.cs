using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// A fumble table (<c>- type: fumbleTable</c>): what happens to a fighter who fumbles, as a list of
/// <see cref="EntityEffect"/>s per entry. A roll of 1 that ties or loses is a fumble; its score (the difference of the two
/// modified rolls times 10, plus a d1000p) picks the entry with the highest <see cref="FumbleEntry.From"/> not above it, or the
/// first entry when the score is below them all. Two tables are read by id: <c>AttackerFumbles</c> (applied to the attacker)
/// and <c>DefenderFumbles</c> (applied to the defender).
/// <code>
/// - type: fumbleTable
///   id: AttackerFumbles
///   entries:
///   - name: Stumble
///     from: 0
///     effects:
///     - type: SomeEffect
/// </code>
/// </summary>
public sealed class FumbleTablePrototype : IPrototype
{
    public const string AttackerId = "AttackerFumbles";
    public const string DefenderId = "DefenderFumbles";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<FumbleEntry> Entries = new();

    /// <summary>The entry a fumble of this score lands on (null when the table is empty).</summary>
    public FumbleEntry? Pick(int score)
    {
        FumbleEntry? best = null, first = null;
        foreach (var e in Entries)
        {
            if (first == null || e.From < first.From) first = e;
            if (e.From <= score && (best == null || e.From > best.From)) best = e;
        }
        return best ?? first;
    }
}

/// <summary>One line of a fumble table: from this score up, these effects happen to the fumbler.</summary>
public sealed class FumbleEntry
{
    public string Name = string.Empty;
    /// <summary>The lowest fumble score this entry covers.</summary>
    public int From;
    public List<EntityEffect> Effects = new();
}
