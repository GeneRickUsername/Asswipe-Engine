using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Dialogue;

/// <summary>Attached to any talkable NPC entity (supports topics, disposition, and state-driven lines).</summary>
public struct DialogueNpcComponent
{
    /// <summary>Logical NPC id matched against dialogue rows (e.g. "CityGateGuard", "PawnBroker").</summary>
    public string NpcId;
    public string DisplayName;
    public string Faction;
    /// <summary>NPC disposition toward the player (0..100, default 50).</summary>
    public int Disposition;
    /// <summary>Current dialogue trigger state (e.g. "DEFAULT", "WRONG_INK", "DODGED_GRAB_PISSED", "SHOT_RETURN").</summary>
    public string CurrentState;
    /// <summary>Optional initial topic ids always shown when talking to this NPC.</summary>
    public List<string>? LocalTopics;
    /// <summary>True while actively locked in conversation with the player.</summary>
    public bool InConversation;

    public static DialogueNpcComponent Default => new()
    {
        NpcId = string.Empty,
        DisplayName = "Townsperson",
        Faction = "Neutral",
        Disposition = 50,
        CurrentState = "DEFAULT"
    };
}

/// <summary>ECS value-type component attaching <see cref="DialogueMemoryState"/> to a player entity.</summary>
public struct DialogueMemoryComponent
{
    public DialogueMemoryState State;
    public static DialogueMemoryComponent Create() => new() { State = new DialogueMemoryState() };
}

/// <summary>Tracks the player's discovered topics, quest journal, world flags, and run state.</summary>
public sealed class DialogueMemoryState
{
    /// <summary>Known topic IDs (unlocks them in the right-hand topic sidebar across all NPCs).</summary>
    public HashSet<string> KnownTopics { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Quest journal stages (QuestId -> Stage).</summary>
    public Dictionary<string, int> JournalStages { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chronological journal log entries visible in the Journal tab.</summary>
    public List<JournalLogEntry> JournalLog { get; } = new();

    /// <summary>Arbitrary story/world flags (e.g. "seed" = "rat_blood", "gate_open" = "true", "karma" = "2").</summary>
    public Dictionary<string, string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional item-possession callback (wired to inventory or game-specific item bag).</summary>
    public Func<string, bool>? HasItemQuery { get; set; }

    /// <summary>Simple fallback item set when no external inventory callback is bound.</summary>
    public HashSet<string> HeldItemTags { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasItem(string itemId) =>
        (HasItemQuery != null && HasItemQuery(itemId)) || HeldItemTags.Contains(itemId);

    public void RecordJournal(string questId, int stage, string text)
    {
        if (string.IsNullOrWhiteSpace(questId)) return;
        JournalStages[questId] = stage;
        if (!string.IsNullOrWhiteSpace(text))
            JournalLog.Add(new JournalLogEntry(questId, stage, text));
    }
}

public sealed record JournalLogEntry(string QuestId, int Stage, string Text);

/// <summary>A slice of NPC dialogue text; non-null <see cref="TopicId"/> indicates a clickable topic hyperlink.</summary>
public readonly record struct DialogueTextSpan(string Text, string? TopicId);

/// <summary>Fired on <see cref="Asswipe.Shared.Engine.EventBus"/> whenever a dialogue entry executes an <c>ActionTag</c>.</summary>
public struct DialogueActionEvent
{
    public Entity Player;
    public Entity Npc;
    public string NpcId;
    public string NodeId;
    /// <summary>Action verb (e.g. "TRY_GRAB_PLAYER", "OPEN_GATE", "GIVE_ITEM", "TRIGGER_RIOT", "END_CONV").</summary>
    public string Action;
    /// <summary>Optional argument after ':' (e.g. "RealWindCharts" for "GIVE_ITEM:RealWindCharts").</summary>
    public string Argument;
}

/// <summary>
/// Pure topic/choice dialogue resolver: top-down filtered row matching, auto-hyperlinking of known/discoverable
/// topic keywords inside NPC lines, topic discovery, journal updates, and branching node lookups.
/// </summary>
public static class DialogueEvaluator
{
    public static IEnumerable<DialogueEntry> AllEntries(PrototypeManager proto) =>
        proto.EnumeratePrototypes<DialogueTablePrototype>().SelectMany(t => t.Entries);

    public static List<DialogueTopicPrototype> AllTopics(PrototypeManager proto) =>
        proto.EnumeratePrototypes<DialogueTopicPrototype>().ToList();

    public static void SeedStartingTopics(PrototypeManager proto, DialogueMemoryState memory)
    {
        foreach (var topic in proto.EnumeratePrototypes<DialogueTopicPrototype>())
            if (topic.StartingKnown) memory.KnownTopics.Add(topic.ID);
    }

    /// <summary>
    /// Selects the highest-priority matching greeting (or topic entry) for <paramref name="npc"/> and <paramref name="topic"/>.
    /// Specific NPC beats faction beats generic fallback, higher <see cref="DialogueEntry.Priority"/> wins,
    /// and earlier row order breaks ties.
    /// </summary>
    public static DialogueEntry? QueryTopic(
        PrototypeManager proto,
        in DialogueNpcComponent npc,
        DialogueMemoryState memory,
        string topic = "Greeting")
    {
        DialogueEntry? best = null;
        int bestScore = int.MinValue;
        int bestOrder = int.MaxValue;

        foreach (var entry in AllEntries(proto))
        {
            if (!MatchesTopic(entry, topic)) continue;
            if (!MatchesActor(entry, npc, out int specificity)) continue;
            if (!MatchesState(entry, npc)) continue;
            if (npc.Disposition < entry.MinDisposition) continue;
            if (!EvaluateConditions(entry.Conditions, npc, memory)) continue;

            // Combine explicit priority with actor/state specificity (top-down precedence)
            int score = entry.Priority * 100 + specificity;
            if (score > bestScore || (score == bestScore && entry.RowOrder < bestOrder))
            {
                bestScore = score;
                bestOrder = entry.RowOrder;
                best = entry;
            }
        }

        return best;
    }

    /// <summary>Direct lookup of a branching <c>NextNode</c> by <see cref="DialogueEntry.NodeId"/>.</summary>
    public static DialogueEntry? FindNode(PrototypeManager proto, string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || nodeId.Equals("END", StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var entry in AllEntries(proto))
            if (string.Equals(entry.NodeId, nodeId, StringComparison.OrdinalIgnoreCase))
                return entry;
        return null;
    }

    /// <summary>
    /// Returns every topic currently askable of <paramref name="npc"/>: topics the player knows (or the NPC locally offers)
    /// for which at least one matching entry exists, sorted alphabetically by display name.
    /// </summary>
    public static List<DialogueTopicPrototype> GetAvailableTopics(
        PrototypeManager proto,
        in DialogueNpcComponent npc,
        DialogueMemoryState memory)
    {
        var candidates = new HashSet<string>(memory.KnownTopics, StringComparer.OrdinalIgnoreCase);
        if (npc.LocalTopics != null)
            foreach (var t in npc.LocalTopics) candidates.Add(t);

        var allTopics = AllTopics(proto).ToDictionary(t => t.ID, StringComparer.OrdinalIgnoreCase);
        var available = new List<DialogueTopicPrototype>();

        foreach (string topicId in candidates)
        {
            if (topicId.Equals("Greeting", StringComparison.OrdinalIgnoreCase)) continue;
            if (QueryTopic(proto, npc, memory, topicId) == null) continue;

            if (allTopics.TryGetValue(topicId, out var topicProto))
                available.Add(topicProto);
            else
                available.Add(new DialogueTopicPrototype { ID = topicId, DisplayName = topicId });
        }

        available.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(
            string.IsNullOrWhiteSpace(a.DisplayName) ? a.ID : a.DisplayName,
            string.IsNullOrWhiteSpace(b.DisplayName) ? b.ID : b.DisplayName));
        return available;
    }

    /// <summary>
    /// Splits <paramref name="line"/> into plain text and clickable topic hyperlinks (longest whole-word match wins).
    /// Also unlocks every hyperlinked topic into <paramref name="memory"/> when <paramref name="autoUnlock"/> is true.
    /// </summary>
    public static List<DialogueTextSpan> ParseHyperlinks(
        string line,
        IEnumerable<DialogueTopicPrototype> topics,
        DialogueMemoryState? memory = null,
        bool autoUnlock = true)
    {
        var spans = new List<DialogueTextSpan>();
        if (string.IsNullOrEmpty(line)) return spans;

        // Build phrase lookup sorted longest-first so "City Gate" matches before "City"
        var phrases = new List<(string Phrase, string TopicId)>();
        foreach (var t in topics)
        {
            foreach (string p in t.AllMatchPhrases())
                if (p.Length >= 2) phrases.Add((p, t.ID));
        }
        phrases.Sort((a, b) => b.Phrase.Length.CompareTo(a.Phrase.Length));

        int pos = 0;
        int plainStart = 0;
        while (pos < line.Length)
        {
            bool matched = false;
            for (int i = 0; i < phrases.Count; i++)
            {
                var (phrase, topicId) = phrases[i];
                if (pos + phrase.Length > line.Length) continue;
                if (!line.AsSpan(pos, phrase.Length).Equals(phrase.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsWordBoundary(line, pos - 1) || !IsWordBoundary(line, pos + phrase.Length)) continue;

                if (pos > plainStart)
                    spans.Add(new DialogueTextSpan(line[plainStart..pos], null));
                spans.Add(new DialogueTextSpan(line[pos..(pos + phrase.Length)], topicId));
                if (autoUnlock && memory != null)
                    memory.KnownTopics.Add(topicId);

                pos += phrase.Length;
                plainStart = pos;
                matched = true;
                break;
            }
            if (!matched) pos++;
        }

        if (plainStart < line.Length)
            spans.Add(new DialogueTextSpan(line[plainStart..], null));

        return spans;
    }

    /// <summary>Applies an entry's side effects (topic unlocks, journal update) and parses its ActionTags.</summary>
    public static List<(string Action, string Argument)> ApplyEntryEffects(
        DialogueEntry entry,
        DialogueMemoryState memory)
    {
        foreach (string topic in entry.AddTopics)
            if (!string.IsNullOrWhiteSpace(topic)) memory.KnownTopics.Add(topic.Trim());

        if (!string.IsNullOrWhiteSpace(entry.JournalId))
            memory.RecordJournal(entry.JournalId, entry.JournalStage, entry.JournalText);

        var actions = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(entry.ActionTag) || entry.ActionTag.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            return actions;

        foreach (string raw in entry.ActionTag.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("NONE", StringComparison.OrdinalIgnoreCase)) continue;
            int colon = raw.IndexOf(':');
            if (colon > 0)
                actions.Add((raw[..colon].Trim(), raw[(colon + 1)..].Trim()));
            else
                actions.Add((raw.Trim(), string.Empty));
        }
        return actions;
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index < 0 || index >= text.Length) return true;
        char c = text[index];
        return !char.IsLetterOrDigit(c) && c != '_';
    }

    private static bool MatchesTopic(DialogueEntry entry, string requestedTopic)
    {
        string entryTopic = string.IsNullOrWhiteSpace(entry.Topic) ? "Greeting" : entry.Topic;
        return string.Equals(entryTopic, requestedTopic, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesActor(DialogueEntry entry, in DialogueNpcComponent npc, out int specificity)
    {
        specificity = 0;
        bool hasNpc = !string.IsNullOrWhiteSpace(entry.Npc) && entry.Npc != "*";
        bool hasFaction = !string.IsNullOrWhiteSpace(entry.Faction) && entry.Faction != "*";

        if (hasNpc)
        {
            if (!string.Equals(entry.Npc, npc.NpcId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(entry.Npc, npc.DisplayName, StringComparison.OrdinalIgnoreCase))
                return false;
            specificity += 20;
        }
        if (hasFaction)
        {
            if (!string.Equals(entry.Faction, npc.Faction, StringComparison.OrdinalIgnoreCase))
                return false;
            specificity += 10;
        }
        if (!string.IsNullOrWhiteSpace(entry.TriggerState) && entry.TriggerState != "*")
            specificity += 5;

        return true;
    }

    private static bool MatchesState(DialogueEntry entry, in DialogueNpcComponent npc)
    {
        if (string.IsNullOrWhiteSpace(entry.TriggerState) || entry.TriggerState == "*") return true;
        string current = string.IsNullOrWhiteSpace(npc.CurrentState) ? "DEFAULT" : npc.CurrentState;
        return string.Equals(entry.TriggerState, current, StringComparison.OrdinalIgnoreCase);
    }

    public static bool EvaluateConditions(string conditions, in DialogueNpcComponent npc, DialogueMemoryState memory)
    {
        if (string.IsNullOrWhiteSpace(conditions)) return true;

        foreach (string clause in conditions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool negate = clause.StartsWith('!');
            string expr = negate ? clause[1..].Trim() : clause;
            bool pass = EvaluateSingleClause(expr, npc, memory);
            if (negate) pass = !pass;
            if (!pass) return false;
        }
        return true;
    }

    private static bool EvaluateSingleClause(string expr, in DialogueNpcComponent npc, DialogueMemoryState memory)
    {
        // Comparison operators: >=, <=, !=, =, >, <
        string[] ops = { ">=", "<=", "!=", "==", "=", ">", "<" };
        string? op = null;
        int opIdx = -1;
        foreach (string candidate in ops)
        {
            int idx = expr.IndexOf(candidate, StringComparison.Ordinal);
            if (idx > 0) { op = candidate; opIdx = idx; break; }
        }

        if (op == null)
        {
            // Bare boolean flag check
            return memory.Flags.TryGetValue(expr, out var v) &&
                   !string.IsNullOrEmpty(v) &&
                   !v.Equals("false", StringComparison.OrdinalIgnoreCase) &&
                   v != "0";
        }

        string lhs = expr[..opIdx].Trim();
        string rhs = expr[(opIdx + op.Length)..].Trim();

        if (lhs.Equals("has", StringComparison.OrdinalIgnoreCase))
        {
            bool has = memory.HasItem(rhs);
            return op == "!=" ? !has : has;
        }

        if (lhs.Equals("state", StringComparison.OrdinalIgnoreCase))
        {
            string cur = string.IsNullOrWhiteSpace(npc.CurrentState) ? "DEFAULT" : npc.CurrentState;
            bool eq = string.Equals(cur, rhs, StringComparison.OrdinalIgnoreCase);
            return op == "!=" ? !eq : eq;
        }

        if (lhs.Equals("disposition", StringComparison.OrdinalIgnoreCase))
            return CompareNumeric(npc.Disposition, rhs, op);

        if (lhs.StartsWith("journal.", StringComparison.OrdinalIgnoreCase))
        {
            string questId = lhs["journal.".Length..];
            int stage = memory.JournalStages.TryGetValue(questId, out int s) ? s : 0;
            return CompareNumeric(stage, rhs, op);
        }

        // Generic flag comparison (e.g. seed=rat_blood, karma>=3)
        memory.Flags.TryGetValue(lhs, out string? flagVal);
        flagVal ??= string.Empty;

        if (op is ">" or ">=" or "<" or "<=")
            return int.TryParse(flagVal, out int lv) && CompareNumeric(lv, rhs, op);

        bool strEq = string.Equals(flagVal, rhs, StringComparison.OrdinalIgnoreCase);
        return op == "!=" ? !strEq : strEq;
    }

    private static bool CompareNumeric(int lhs, string rhsText, string op)
    {
        if (!int.TryParse(rhsText, out int rhs)) return false;
        return op switch
        {
            ">=" => lhs >= rhs,
            "<=" => lhs <= rhs,
            ">" => lhs > rhs,
            "<" => lhs < rhs,
            "!=" => lhs != rhs,
            _ => lhs == rhs
        };
    }
}
