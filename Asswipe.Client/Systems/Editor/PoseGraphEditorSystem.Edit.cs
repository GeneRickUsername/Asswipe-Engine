using System.Globalization;
using Asswipe.Client.Systems.Combat;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Editing the pose graph's connections. Pick a start pose (click) and an end pose (Shift+click), then:
/// <list type="bullet">
/// <item><b>Connect</b> adds the end pose to the start pose's pool (<see cref="AttackDefinition.Next"/>), <b>Remove</b>
/// takes it out.</item>
/// <item>The time field sets the transition time from start to end: an entry in the start pose's
/// <see cref="AttackDefinition.Times"/> (a per-connection time). <b>Default</b> drops it, so the connection takes the end
/// pose's own time again. The implicit way back to a strike's return pose can be retimed the same way.</item>
/// </list>
/// Edits apply to the loaded prototype at once (fighters use them straight away, the derived timings are worked out again
/// through <see cref="CombatWeaponPrototype.InvalidateGraph"/>). <b>Save</b> writes the pools and times into the weapon's
/// poseGraph in its YAML (<see cref="PoseGraphAuthoring"/>); <b>Revert</b> puts back what was loaded or last saved.
/// </summary>
public sealed partial class PoseGraphEditorSystem
{
    public const float MinTime = 0.01f;

    private bool _dirty;
    private string _snapshotWeapon = string.Empty;
    private readonly Dictionary<string, (List<string> Next, Dictionary<string, float>? Times, string ReturnTo, AttackLimb Limb)> _snapshot = new(StringComparer.Ordinal);
    private Entity _edgeLabel, _timeInput, _saveButton, _penaltyInput;
    private int _snapshotPenalty;

    /// <summary>Connection edits not yet saved (tests, the panel).</summary>
    public bool Dirty => _dirty;
    public string LastSavePath { get; private set; } = string.Empty;

    private void AttachEditing(Entity root)
    {
        AttachNodes(root);
        _edgeLabel = Proto.FindWidget(root, "EdgeLabel");
        _timeInput = Proto.FindWidget(root, "TimeInput");
        _saveButton = Proto.FindWidget(root, "SaveButton");
        _penaltyInput = Proto.FindWidget(root, "PenaltyInput");
    }

    private void DetachEditing()
    {
        DetachNodes();
        _edgeLabel = _timeInput = _saveButton = _penaltyInput = Entity.Null;
    }

    /// <summary>Remembers the weapon's pools and times as loaded (or saved), for Revert.</summary>
    private void TakeSnapshot(CombatWeaponPrototype w)
    {
        _snapshot.Clear();
        _snapshotNodes.Clear();
        _snapshotNodes.AddRange(w.PoseGraph);
        _snapshotWeapon = w.ID;
        _snapshotPenalty = w.MovesetPenalty;
        foreach (var n in w.PoseGraph)
            _snapshot[n.Name] = (new List<string>(n.Next), n.Times != null ? new Dictionary<string, float>(n.Times) : null, n.ReturnTo, n.Limb);
        _dirty = false;
    }

    private CombatWeaponPrototype? EditableWeapon(out string why)
    {
        why = string.Empty;
        var w = _graph.Weapon;
        if (w == null || !_graph.PoseMode) { why = "Only weapons with a poseGraph can be edited here."; return null; }
        return w;
    }

    private bool PickedPair(out AttackDefinition from, out AttackDefinition to, out string why)
    {
        from = to = null!;
        why = string.Empty;
        if (_from < 0 || _to < 0 || _graph.Nodes[_from].Move == null || _graph.Nodes[_to].Move == null)
        {
            why = "Pick a start pose (click) and an end pose (Shift+click) first.";
            return false;
        }
        from = _graph.Nodes[_from].Move!;
        to = _graph.Nodes[_to].Move!;
        return true;
    }

    /// <summary>The start pose goes to the end pose: in its pool, or as its way back when nothing is pressed.</summary>
    private static bool Connected(CombatWeaponPrototype w, AttackDefinition from, AttackDefinition to, out bool implicitReturn)
    {
        implicitReturn = false;
        if (from.Next.Contains(to.Name)) return true;
        if (from.Stage is PoseStage.Strike or PoseStage.Recovery && (w.PoseNode(from.ReturnTo) ?? w.GuardNode) == to)
        {
            implicitReturn = true;
            return true;
        }
        return false;
    }

    /// <summary>Connects the picked start pose to the picked end pose (tests and the Connect button).</summary>
    public bool Connect(float? time = null)
    {
        var w = EditableWeapon(out string why);
        if (w == null || !PickedPair(out var from, out var to, out why)) { SetStatus(why); return false; }
        if (to.Stage == PoseStage.Guard)
        {
            // Into a guard: that is where the pose settles when nothing is pressed (its returnTo), not a press.
            if (from.Stage is not (PoseStage.Strike or PoseStage.Recovery)) { SetStatus($"Only a strike or recovery pose settles into a guard ({from.Name} is a {from.Stage})."); return false; }
            if (from.ReturnTo == to.Name) { SetStatus($"{from.Name} already settles into {to.Name}."); return false; }
            from.ReturnTo = to.Name;
            if (time is float tg) SetTime(from, to, tg);
            Edited($"{from.Name} now settles into the guard {to.Name} when nothing is pressed.");
            return true;
        }
        if (from.Next.Contains(to.Name)) { SetStatus($"{from.Name} already goes to {to.Name}."); return false; }
        from.Next.Add(to.Name);
        if (time is float t) SetTime(from, to, t);
        Edited($"Connected {from.Name} > {to.Name} ({CombatWeaponPrototype.EdgeTime(from, to):0.00} s).");
        return true;
    }

    /// <summary>Takes the picked end pose out of the start pose's pool (and drops its own time for it).</summary>
    public bool Disconnect()
    {
        var w = EditableWeapon(out string why);
        if (w == null || !PickedPair(out var from, out var to, out why)) { SetStatus(why); return false; }
        if (to.Stage == PoseStage.Guard && from.ReturnTo == to.Name && to.Name != CombatWeaponPrototype.DefaultGuardName)
        {
            from.ReturnTo = CombatWeaponPrototype.DefaultGuardName;
            from.Times?.Remove(to.Name);
            if (from.Times is { Count: 0 }) from.Times = null;
            Edited($"{from.Name} settles back into whichever guard the fighter is in again.");
            return true;
        }
        if (!from.Next.Remove(to.Name))
        {
            SetStatus(Connected(w, from, to, out bool ret) && ret
                ? $"{from.Name} > {to.Name} is the automatic way back when nothing is pressed (its returnTo). You can retime it, but not remove it here."
                : $"{from.Name} doesn't go to {to.Name}.");
            return false;
        }
        bool stillReturn = Connected(w, from, to, out bool implicitReturn) && implicitReturn;
        if (!stillReturn) from.Times?.Remove(to.Name);
        if (from.Times is { Count: 0 }) from.Times = null;
        Edited($"Removed {from.Name} > {to.Name}.");
        return true;
    }

    /// <summary>Sets the picked connection's time (seconds at agility 1001). Null puts back the end pose's own time.</summary>
    public bool SetConnectionTime(float? seconds)
    {
        var w = EditableWeapon(out string why);
        if (w == null || !PickedPair(out var from, out var to, out why)) { SetStatus(why); return false; }
        if (!Connected(w, from, to, out _)) { SetStatus($"{from.Name} doesn't go to {to.Name}: Connect them first."); return false; }
        if (seconds is float t) SetTime(from, to, t);
        else
        {
            from.Times?.Remove(to.Name);
            if (from.Times is { Count: 0 }) from.Times = null;
        }
        Edited($"{from.Name} > {to.Name}: {CombatWeaponPrototype.EdgeTime(from, to):0.00} s{(seconds == null ? " (the end pose's own time)" : "")}.");
        return true;
    }

    private static void SetTime(AttackDefinition from, AttackDefinition to, float t)
    {
        t = MathF.Round(MathF.Max(MinTime, t), 3);
        from.Times ??= new Dictionary<string, float>();
        from.Times[to.Name] = t;
    }

    /// <summary>The worst flat penalty a moveset can have.</summary>
    private const int WorstPenalty = -20;

    /// <summary>Sets the moveset's flat penalty (zero or negative) on attack, defense and speed until a fighter is proficient.</summary>
    public void SetPenalty(int penalty)
    {
        var w = EditableWeapon(out string why);
        if (w == null) { SetStatus(why); return; }
        w.MovesetPenalty = Math.Clamp(penalty, WorstPenalty, 0);
        _dirty = true;
        _uiDirty = true;
        SetStatus($"Moveset penalty {w.MovesetPenalty}. Unsaved.");
    }

    /// <summary>The fields show what is set, except for the one that is typed in.</summary>
    private void RefreshFields()
    {
        if (_penaltyInput != _interaction.FocusedWidget) SetText(_penaltyInput, _graph.Weapon?.MovesetPenalty.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        if (_timeInput == _interaction.FocusedWidget) return;
        SetText(_timeInput, _graph is { PoseMode: true, Weapon: { } w } && PickedPair(out var from, out var to, out _) && Connected(w, from, to, out _)
            ? CombatWeaponPrototype.EdgeTime(from, to).ToString("0.###", CultureInfo.InvariantCulture) : string.Empty);
    }

    private void Edited(string status)
    {
        _dirty = true;
        if (_graph.Weapon is { } w)
        {
            PoseGraphLimbs.Sync(w, _strikePoses);
            w.InvalidateGraph();
        }
        RebuildInPlace();
        SetStatus(status + " Unsaved.");
    }

    /// <summary>Rebuilds the graph after an edit, keeping the staged characters (moved to their new spots) and the picks.</summary>
    private void RebuildInPlace()
    {
        var w = _graph.Weapon;
        if (w == null) return;
        string fromName = _from >= 0 ? _graph.Nodes[_from].Name : string.Empty;
        string toName = _to >= 0 ? _graph.Nodes[_to].Name : string.Empty;
        var oldNames = _graph.Nodes.Select(n => n.Name).ToList();
        _graph = PoseGraph.Build(w, GrabTime());
        _from = _graph.Node(fromName)?.Index ?? -1;
        _to = _graph.Node(toName)?.Index ?? -1;

        if (!_graph.Nodes.Select(n => n.Name).SequenceEqual(oldNames) || _actors.Count != _graph.Nodes.Count) SpawnActors();
        else
        {
            for (int i = 0; i < _actors.Count; i++) Place(_actors[i], World(_graph.Nodes[i].Position));
            Place(_stage, World(StageSpot));
            if (_floor.IsAlive())
            {
                GraphBounds(out var min, out var max);
                min -= new System.Numerics.Vector2(1.8f);
                max += new System.Numerics.Vector2(1.8f);
                _floor.Get<TransformComponent>().Position = World((min + max) * 0.5f, -0.03f);
                _floor.Get<MapBrushComponent>().Size = new System.Numerics.Vector3(max.X - min.X, 0.06f, max.Y - min.Y);
            }
        }
        RebuildPath(play: true);
    }

    private void Place(Entity e, Silk.NET.Maths.Vector3D<double> at)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<TransformComponent>()) return;
        e.Get<TransformComponent>().Position = at;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
    }

    /// <summary>Writes the pools and times to the weapon's YAML.</summary>
    public bool Save()
    {
        var w = EditableWeapon(out string why);
        if (w == null) { SetStatus(why); return false; }
        try
        {
            if (PoseGraphLimbs.Sync(w, _strikePoses)) _dirty = true;
            LastSavePath = PoseGraphAuthoring.Save(w, out int nodes);
            TakeSnapshot(w);
            SetStatus($"Saved {nodes} poses to {System.IO.Path.GetFileName(LastSavePath)}.");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Save failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Puts back the pools and times as loaded or last saved.</summary>
    public void Revert()
    {
        var w = _graph.Weapon;
        if (w == null || w.ID != _snapshotWeapon) return;
        // Poses added since go, removed ones come back (the same list object: Moves points at it).
        w.PoseGraph.Clear();
        w.PoseGraph.AddRange(_snapshotNodes);
        foreach (var n in w.PoseGraph)
        {
            if (!_snapshot.TryGetValue(n.Name, out var s)) continue;
            n.Next = new List<string>(s.Next);
            n.Times = s.Times != null ? new Dictionary<string, float>(s.Times) : null;
            n.ReturnTo = s.ReturnTo;
            n.Limb = s.Limb;
        }
        w.MovesetPenalty = _snapshotPenalty;
        _dirty = false;
        w.InvalidateGraph();
        RebuildInPlace();
        SetStatus("Reverted the connections.");
    }

    private bool HandleEdit(string action, string text)
    {
        if (HandleNodes(action, text)) return true;
        switch (action)
        {
            case "pg:connect": Connect(); return true;
            case "pg:disconnect": Disconnect(); return true;
            case "pg:time-default": SetConnectionTime(null); return true;
            case "pg:time-set":
                string s = (text.Length > 0 ? text : GetText(_timeInput)).Trim().TrimEnd('s', 'S').Trim();
                if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float t) && t > 0f) SetConnectionTime(t);
                else SetStatus($"'{s}' isn't a time in seconds.");
                return true;
            case "pg:penalty-set":
                if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int penalty)) SetPenalty(penalty);
                else SetStatus($"'{text}' isn't a whole number.");
                return true;
            case "pg:save": Save(); return true;
            case "pg:revert": Revert(); return true;
        }
        return false;
    }

    private string EdgeText()
    {
        if (!_graph.PoseMode) return "Connections can be edited on pose-graph weapons (Fists).";
        if (!PickedPair(out var from, out var to, out string why)) return why;
        var w = _graph.Weapon!;
        if (!Connected(w, from, to, out bool ret)) return $"{from.Name} > {to.Name}: not connected\n(Connect adds {to.Name} to {from.Name}'s pool)";
        float t = CombatWeaponPrototype.EdgeTime(from, to);
        bool own = from.Times != null && from.Times.ContainsKey(to.Name);
        return $"{from.Name} > {to.Name}: {t:0.00} s\n" + (own ? $"set on {from.Name}" : $"{to.Name}'s own time") + (ret ? ", way back (nothing pressed)" : "");
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;
}
