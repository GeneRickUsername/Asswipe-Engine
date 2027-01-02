using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Dialogue;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Dialogue;

/// <summary>
/// Hyperlinked topic-and-choice dialogue controller:
/// <list type="bullet">
/// <item>Press <c>E</c> near any NPC carrying <see cref="DialogueNpcComponent"/> (or run <c>talk &lt;npcId&gt;</c> in dev console).</item>
/// <item>Displays filtered greeting/topic responses, auto-hyperlinks mentioned topic keywords so clicking them
/// unlocks &amp; queries them across all NPCs, renders inline branching choices (<c>Choice1..3</c>), and provides a
/// discovered-topics sidebar + Journal view.</item>
/// <item>Action tags such as <c>TRY_GRAB_PLAYER</c> immediately close dialogue and fire
/// <see cref="DialogueActionEvent"/> so gameplay systems handle physical reactions in real time.</item>
/// </list>
/// </summary>
public sealed class TopicDialogueSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -76;

    private const float TalkRangeMeters = 3.2f;
    private const int MaxTranscriptLines = 6;
    private const int MaxVisibleTopics = 16;

    private readonly QueryDescription _players = new QueryDescription()
        .WithAll<CombatMovementComponent, TransformComponent>();
    private readonly QueryDescription _npcs = new QueryDescription()
        .WithAll<DialogueNpcComponent, TransformComponent>();

    private Entity _root = Entity.Null;
    private Entity _npcNameLabel, _dispLabel, _journalBtnLabel, _transcriptList, _hyperlinkRow, _choiceList, _topicList;
    private Entity _activePlayer = Entity.Null;
    private Entity _activeNpc = Entity.Null;
    private DialogueEntry? _currentEntry;
    private bool _showingJournal;
    private bool _dirty;

    private readonly List<(string Speaker, string Line)> _transcript = new();
    private readonly List<DialogueTextSpan> _currentSpans = new();
    private readonly List<Entity> _spawnedTranscript = new();
    private readonly List<Entity> _spawnedLinks = new();
    private readonly List<Entity> _spawnedChoices = new();
    private readonly List<Entity> _spawnedTopics = new();

    public bool IsOpen => _root.IsAlive() && _activeNpc.IsAlive();
    public Entity ActiveNpc => _activeNpc;

    public override void RegisterSystem()
    {
        _console.Commands.Register("talk", "talk [npcId]", "Start topic dialogue with the nearest NPC or by NpcId.", ctx =>
        {
            Entity player = FindPlayer();
            if (player == Entity.Null) { ctx.Error("No player entity found."); return; }
            string targetId = ctx.Args.Length > 0 ? ctx.Args[0] : string.Empty;
            Entity npc = string.IsNullOrEmpty(targetId) ? FindNearestTalkableNpc(player, 12f) : FindNpcById(targetId);
            if (npc == Entity.Null) { ctx.Error(string.IsNullOrEmpty(targetId) ? "No talkable NPC nearby." : $"NPC '{targetId}' not found."); return; }
            OpenConversation(player, npc);
            ctx.Success($"Talking to {npc.Get<DialogueNpcComponent>().DisplayName}.");
        });

        _console.Commands.Register("topics", "topics", "List currently discovered dialogue topics.", ctx =>
        {
            Entity player = FindPlayer();
            if (player == Entity.Null) { ctx.Error("No player entity found."); return; }
            var mem = EnsureMemory(player);
            ctx.Print($"Known topics ({mem.KnownTopics.Count}): {string.Join(", ", mem.KnownTopics.OrderBy(t => t))}");
        });
    }

    public override void Update(float deltaTime)
    {
        if (IsOpen)
        {
            Input.SetCursorMode(EngineCursorMode.Normal);
            if (Input.IsKeyPressedRaw(Key.Escape) || !_activeNpc.IsAlive())
            {
                CloseConversation();
                return;
            }
            if (_dirty) RebuildView();
            return;
        }

        if (_console.IsOpen || Input.IsKeyboardCapturedByUi) return;

        if (Input.IsKeyPressedRaw(Key.E))
        {
            Entity player = FindPlayer();
            if (player == Entity.Null) return;
            Entity npc = FindNearestTalkableNpc(player, TalkRangeMeters);
            if (npc != Entity.Null)
                OpenConversation(player, npc);
        }
    }

    public void OpenConversation(Entity player, Entity npc)
    {
        if (!player.IsAlive() || !npc.IsAlive() || !npc.Has<DialogueNpcComponent>()) return;
        CloseConversation();

        _activePlayer = player;
        _activeNpc = npc;
        _showingJournal = false;
        _transcript.Clear();
        _currentSpans.Clear();

        ref var npcComp = ref npc.Get<DialogueNpcComponent>();
        npcComp.InConversation = true;

        var memory = EnsureMemory(player);
        DialogueEvaluator.SeedStartingTopics(Proto, memory);

        _root = Proto.SpawnWidget("TopicDialogue");
        if (_root == Entity.Null)
        {
            LogError("[TopicDialogue] Failed to spawn TopicDialogue widget prototype.");
            npcComp.InConversation = false;
            _activeNpc = Entity.Null;
            return;
        }

        _npcNameLabel = Proto.FindWidget(_root, "NpcNameLabel");
        _dispLabel = Proto.FindWidget(_root, "DispositionLabel");
        _journalBtnLabel = Proto.FindWidget(_root, "JournalToggleLabel");
        _transcriptList = Proto.FindWidget(_root, "TranscriptList");
        _hyperlinkRow = Proto.FindWidget(_root, "HyperlinkRow");
        _choiceList = Proto.FindWidget(_root, "ChoiceList");
        _topicList = Proto.FindWidget(_root, "TopicList");

        var greeting = DialogueEvaluator.QueryTopic(Proto, npcComp, memory, "Greeting");
        if (greeting != null)
        {
            PresentEntry(greeting, memory);
        }
        else
        {
            _transcript.Add((npcComp.DisplayName, "..."));
            _dirty = true;
        }
    }

    public void CloseConversation()
    {
        if (_activeNpc.IsAlive() && _activeNpc.Has<DialogueNpcComponent>())
            _activeNpc.Get<DialogueNpcComponent>().InConversation = false;

        if (_root.IsAlive())
            Proto.DespawnWidget(_root);

        _root = Entity.Null;
        _activeNpc = Entity.Null;
        _activePlayer = Entity.Null;
        _currentEntry = null;
        _spawnedTranscript.Clear();
        _spawnedLinks.Clear();
        _spawnedChoices.Clear();
        _spawnedTopics.Clear();
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (!IsOpen || !ev.Widget.IsAlive()) return;
        switch (ev.Action)
        {
            case "dlg:close":
                CloseConversation();
                break;

            case "dlg:journal":
                _showingJournal = !_showingJournal;
                _dirty = true;
                break;

            case "dlg:topic":
                if (ev.Widget.Has<ListRowComponent>())
                    AskTopic(ev.Widget.Get<ListRowComponent>().Key);
                break;

            case "dlg:choice":
                if (ev.Widget.Has<ListRowComponent>())
                    SelectChoice(ev.Widget.Get<ListRowComponent>().Key);
                break;
        }
    }

    public void AskTopic(string topicId)
    {
        if (!IsOpen || string.IsNullOrWhiteSpace(topicId)) return;
        var memory = EnsureMemory(_activePlayer);
        memory.KnownTopics.Add(topicId);
        _showingJournal = false;

        ref readonly var npcComp = ref _activeNpc.Get<DialogueNpcComponent>();
        var entry = DialogueEvaluator.QueryTopic(Proto, npcComp, memory, topicId);
        if (entry != null)
        {
            PresentEntry(entry, memory);
        }
        else
        {
            _transcript.Add((npcComp.DisplayName, $"I don't know anything about {topicId}."));
            _currentSpans.Clear();
            _currentEntry = null;
            _dirty = true;
        }
    }

    public void SelectChoice(string nextNodeId)
    {
        if (!IsOpen) return;
        if (string.IsNullOrWhiteSpace(nextNodeId) || nextNodeId.Equals("END", StringComparison.OrdinalIgnoreCase))
        {
            CloseConversation();
            return;
        }

        var memory = EnsureMemory(_activePlayer);
        var next = DialogueEvaluator.FindNode(Proto, nextNodeId);
        if (next != null)
            PresentEntry(next, memory);
        else
            CloseConversation();
    }

    private void PresentEntry(DialogueEntry entry, DialogueMemoryState memory)
    {
        _currentEntry = entry;
        ref readonly var npcComp = ref _activeNpc.Get<DialogueNpcComponent>();
        string speaker = string.IsNullOrWhiteSpace(entry.Speaker) ? npcComp.DisplayName : entry.Speaker;

        var allTopics = DialogueEvaluator.AllTopics(Proto);
        _currentSpans.Clear();
        _currentSpans.AddRange(DialogueEvaluator.ParseHyperlinks(entry.Line, allTopics, memory, autoUnlock: true));

        _transcript.Add((speaker, entry.Line));
        while (_transcript.Count > MaxTranscriptLines)
            _transcript.RemoveAt(0);

        var actions = DialogueEvaluator.ApplyEntryEffects(entry, memory);
        bool closeNow = false;
        foreach (var (action, arg) in actions)
        {
            var ev = new DialogueActionEvent
            {
                Player = _activePlayer,
                Npc = _activeNpc,
                NpcId = npcComp.NpcId,
                NodeId = entry.NodeId,
                Action = action,
                Argument = arg
            };
            EventBus.Send(ref ev);

            if (action.Equals("END_CONV", StringComparison.OrdinalIgnoreCase) ||
                action.Equals("TRY_GRAB_PLAYER", StringComparison.OrdinalIgnoreCase))
            {
                closeNow = true;
            }
        }

        if (closeNow)
        {
            CloseConversation();
            return;
        }

        _dirty = true;
    }

    private void RebuildView()
    {
        _dirty = false;
        if (!IsOpen) return;

        ref readonly var npcComp = ref _activeNpc.Get<DialogueNpcComponent>();
        var memory = EnsureMemory(_activePlayer);

        SetText(_npcNameLabel, npcComp.DisplayName);
        SetText(_dispLabel, $"Disposition: {npcComp.Disposition}");
        SetText(_journalBtnLabel, _showingJournal ? "Chat" : "Journal");

        ClearWidgets(_spawnedTranscript);
        ClearWidgets(_spawnedLinks);
        ClearWidgets(_spawnedChoices);
        ClearWidgets(_spawnedTopics);

        if (_showingJournal)
        {
            var entries = memory.JournalLog.TakeLast(MaxTranscriptLines).ToList();
            if (entries.Count == 0)
            {
                SpawnTranscriptRow("(Your journal is empty.)", new Vector4(0.72f, 0.68f, 0.60f, 1f));
            }
            else
            {
                foreach (var j in entries)
                    SpawnTranscriptWrapped($"[{j.QuestId} #{j.Stage}] {j.Text}", new Vector4(0.93f, 0.90f, 0.83f, 1f));
            }
        }
        else
        {
            var wrappedLines = new List<(string Text, Vector4 Color)>();
            foreach (var (speaker, line) in _transcript)
            {
                wrappedLines.Add(($"{speaker}:", new Vector4(0.95f, 0.84f, 0.58f, 1f)));
                foreach (string seg in WrapText(line, 68))
                    wrappedLines.Add(("  " + seg, new Vector4(0.93f, 0.90f, 0.83f, 1f)));
            }
            foreach (var (text, col) in wrappedLines.TakeLast(7))
                SpawnTranscriptRow(text, col);

            var shownLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var span in _currentSpans)
            {
                if (span.TopicId == null || !shownLinks.Add(span.TopicId)) continue;
                if (_spawnedLinks.Count >= 4) break;
                Entity pill = Proto.SpawnWidget("DialogueHyperlinkPill", parent: _hyperlinkRow);
                if (pill == Entity.Null) continue;
                pill.Get<ListRowComponent>().Key = span.TopicId;
                SetText(Proto.FindWidget(pill, "Label"), span.Text);
                _spawnedLinks.Add(pill);
            }

            if (_currentEntry != null)
            {
                for (int i = 0; i < _currentEntry.Choices.Count; i++)
                {
                    var ch = _currentEntry.Choices[i];
                    Entity row = Proto.SpawnWidget("DialogueChoiceRow", parent: _choiceList);
                    if (row == Entity.Null) continue;
                    row.Get<ListRowComponent>().Key = ch.NextNode;
                    SetText(Proto.FindWidget(row, "Label"), $"{i + 1}. {ch.Text}");
                    _spawnedChoices.Add(row);
                }
            }
        }

        var topics = DialogueEvaluator.GetAvailableTopics(Proto, npcComp, memory);
        for (int i = 0; i < Math.Min(topics.Count, MaxVisibleTopics); i++)
        {
            var t = topics[i];
            Entity row = Proto.SpawnWidget("DialogueTopicRow", parent: _topicList);
            if (row == Entity.Null) continue;
            row.Get<ListRowComponent>().Key = t.ID;
            SetText(Proto.FindWidget(row, "Label"), string.IsNullOrWhiteSpace(t.DisplayName) ? t.ID : t.DisplayName);
            _spawnedTopics.Add(row);
        }
    }

    private void SpawnTranscriptWrapped(string text, Vector4 color)
    {
        foreach (string seg in WrapText(text, 70))
            SpawnTranscriptRow(seg, color);
    }

    private void SpawnTranscriptRow(string text, Vector4? color = null)
    {
        Entity row = Proto.SpawnWidget("DialogueTranscriptLine", parent: _transcriptList);
        if (row == Entity.Null) return;
        if (row.Has<WidgetTextComponent>())
        {
            ref var wt = ref row.Get<WidgetTextComponent>();
            wt.Text = text;
            if (color.HasValue) wt.Color = color.Value;
        }
        _spawnedTranscript.Add(row);
    }

    private static List<string> WrapText(string text, int maxChars)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cur = new System.Text.StringBuilder();
        foreach (string w in words)
        {
            if (cur.Length > 0 && cur.Length + 1 + w.Length > maxChars)
            {
                lines.Add(cur.ToString());
                cur.Clear();
            }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(w);
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        return lines;
    }

    private void ClearWidgets(List<Entity> list)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i].IsAlive()) Proto.DespawnWidget(list[i]);
        list.Clear();
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }

    private DialogueMemoryState EnsureMemory(Entity player)
    {
        if (!player.Has<DialogueMemoryComponent>())
            AddComponent(player, DialogueMemoryComponent.Create());
        ref var comp = ref player.Get<DialogueMemoryComponent>();
        comp.State ??= new DialogueMemoryState();
        return comp.State;
    }

    private Entity FindPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in _players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (m.PlayerControlled && found == Entity.Null) found = e;
        });
        return found;
    }

    private Entity FindNearestTalkableNpc(Entity player, float maxRange)
    {
        var pPos = player.Get<TransformComponent>().Position;
        Entity best = Entity.Null;
        double bestD2 = maxRange * maxRange;
        Core.World.Query(in _npcs, (Entity e, ref TransformComponent t) =>
        {
            if (e == player) return;
            double d2 = (t.Position - pPos).LengthSquared;
            if (d2 < bestD2) { bestD2 = d2; best = e; }
        });
        return best;
    }

    private Entity FindNpcById(string npcId)
    {
        Entity found = Entity.Null;
        Core.World.Query(in _npcs, (Entity e, ref DialogueNpcComponent d) =>
        {
            if (found == Entity.Null &&
                (string.Equals(d.NpcId, npcId, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(d.DisplayName, npcId, StringComparison.OrdinalIgnoreCase)))
                found = e;
        });
        return found;
    }
}
