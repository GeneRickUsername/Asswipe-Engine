using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Dialogue;

/// <summary>
/// A hyperlinked clickable dialogue topic (e.g. "latest rumors", "Island 2", "City Gate").
/// Any NPC dialogue line containing <see cref="DisplayName"/> or one of <see cref="Aliases"/> is automatically
/// hyperlinked in the chat UI and unlocks the topic in the player's known-topics sidebar.
/// </summary>
public sealed class DialogueTopicPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Text matched inside NPC responses and shown in the player's topic sidebar.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Alternate words/phrases that also hyperlink to this topic (e.g. "wind charts", "charts").</summary>
    public List<string> Aliases { get; set; } = new();

    /// <summary>When true, the player starts the game already knowing this topic (e.g. "latest rumors", "Island 2").</summary>
    public bool StartingKnown { get; set; }

    /// <summary>Optional grouping tag ("rumors", "people", "places", "quest").</summary>
    public string Category { get; set; } = "general";

    public IEnumerable<string> AllMatchPhrases()
    {
        string primary = string.IsNullOrWhiteSpace(DisplayName) ? ID : DisplayName;
        if (!string.IsNullOrWhiteSpace(primary)) yield return primary;
        foreach (var a in Aliases)
            if (!string.IsNullOrWhiteSpace(a)) yield return a;
    }
}

/// <summary>One player-selectable choice inside a dialogue entry.</summary>
public sealed class DialogueChoice
{
    public string Text { get; set; } = string.Empty;
    public string NextNode { get; set; } = "END";
}

/// <summary>
/// A single filtered topic/response dialogue row.
/// Directly maps 1:1 to Excel/CSV columns (branching choices plus optional topic/condition/journal columns).
/// </summary>
public sealed class DialogueEntry
{
    public string NodeId { get; set; } = string.Empty;

    /// <summary>Target NPC id (e.g. "CityGateGuard", "PawnBroker"), or "*" / empty for any NPC.</summary>
    public string Npc { get; set; } = string.Empty;

    /// <summary>Optional faction filter (e.g. "Guards", "Clerks", "Goblins").</summary>
    public string Faction { get; set; } = string.Empty;

    /// <summary>Topic id (e.g. "Greeting", "latest_rumors", "Island 2"). Empty defaults to "Greeting" for entry nodes.</summary>
    public string Topic { get; set; } = string.Empty;

    /// <summary>
    /// Required NPC state tag (e.g. "DEFAULT", "WRONG_INK", "DODGED_GRAB_PISSED", "SHOT_RETURN"), or empty/"*" for any.
    /// </summary>
    public string TriggerState { get; set; } = string.Empty;

    /// <summary>Higher priority rows are evaluated first (top-to-bottom table order breaks ties).</summary>
    public int Priority { get; set; }

    /// <summary>Minimum NPC disposition (0..100) required for this line to fire.</summary>
    public int MinDisposition { get; set; }

    /// <summary>
    /// Semicolon-separated condition expressions: <c>flag=val</c>, <c>!flag</c>, <c>seed=rat_blood</c>,
    /// <c>has=ItemId</c>, <c>!has=ItemId</c>, <c>journal.Main&gt;=20</c>, <c>state=SHOT_RETURN</c>.
    /// </summary>
    public string Conditions { get; set; } = string.Empty;

    public string Speaker { get; set; } = string.Empty;
    public string Line { get; set; } = string.Empty;

    public List<DialogueChoice> Choices { get; set; } = new();

    /// <summary>
    /// Gameplay action fired when this line plays (e.g. <c>TRY_GRAB_PLAYER</c>, <c>OPEN_GATE</c>,
    /// <c>GIVE_ITEM:RealWindCharts</c>, <c>TAKE_ITEM:Papers</c>, <c>TRIGGER_RIOT</c>, <c>END_CONV</c>).
    /// Multiple actions can be separated by <c>;</c>.
    /// </summary>
    public string ActionTag { get; set; } = "NONE";

    /// <summary>Optional semicolon/comma-separated topic IDs explicitly unlocked when this line is spoken.</summary>
    public List<string> AddTopics { get; set; } = new();

    /// <summary>Optional journal quest ID updated when this line plays.</summary>
    public string JournalId { get; set; } = string.Empty;

    /// <summary>Journal stage number recorded when <see cref="JournalId"/> is non-empty.</summary>
    public int JournalStage { get; set; }

    /// <summary>Optional journal log text appended to the player's journal.</summary>
    public string JournalText { get; set; } = string.Empty;

    /// <summary>Preserves original row order within a sheet for top-to-bottom tie-breaking.</summary>
    [YamlIgnore] public int RowOrder { get; set; }
}

/// <summary>A table of dialogue rows (authored in YAML, CSV, TSV, or Excel .xlsx).</summary>
public sealed class DialogueTablePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<DialogueEntry> Entries { get; set; } = new();
}
