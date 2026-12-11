using Asswipe.Shared.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Adding and removing poses. <b>Add pose</b> puts a saved pose (Assets/Prototypes/Poses, authored in the Animation
/// Editor) into the weapon's pose graph as a new node: the pose for the upper body, optionally a legs pose, a stage (windup,
/// strike or recovery), a name and the time it takes to move into it. When a start pose is picked the new pose goes into
/// its pool, and a new strike takes its combat settings (limb, aim, power, damage, input) from the start pose when that
/// is a strike too, so a JabAlt added from Jab hits like a jab. <b>Remove pose</b> takes the picked end pose out, along
/// with every connection to it. Save writes new poses as new lines and drops removed ones (<see cref="PoseGraphAuthoring"/>).
/// </summary>
public sealed partial class PoseGraphEditorSystem
{
    private static readonly PoseStage[] AddStages = { PoseStage.Strike, PoseStage.Windup, PoseStage.Recovery, PoseStage.Guard };

    private readonly List<string> _poseIds = new();
    private int _addPose = -1, _addLegs = -1, _addStage;
    private Entity _addPoseLabel, _addLegsLabel, _addStageLabel, _addNameInput;
    private string _addName = string.Empty;
    /// <summary>The weapon's node list as loaded or saved, for Revert (the nodes themselves).</summary>
    private readonly List<AttackDefinition> _snapshotNodes = new();

    public IReadOnlyList<string> PoseIds => _poseIds;

    private void AttachNodes(Entity root)
    {
        _addPoseLabel = Proto.FindWidget(root, "AddPoseLabel");
        _addLegsLabel = Proto.FindWidget(root, "AddLegsLabel");
        _addStageLabel = Proto.FindWidget(root, "AddStageLabel");
        _addNameInput = Proto.FindWidget(root, "AddNameInput");
        RefreshPoseIds();
    }

    private void DetachNodes() => _addPoseLabel = _addLegsLabel = _addStageLabel = _addNameInput = Entity.Null;

    private void RefreshPoseIds()
    {
        string? keep = _addPose >= 0 && _addPose < _poseIds.Count ? _poseIds[_addPose] : null;
        string? keepLegs = _addLegs >= 0 && _addLegs < _poseIds.Count ? _poseIds[_addLegs] : null;
        _poseIds.Clear();
        _poseIds.AddRange(Proto.EnumeratePrototypes<PosePrototype>().Select(p => p.ID).Where(id => !id.StartsWith("__", StringComparison.Ordinal)).OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
        _addPose = keep != null ? _poseIds.IndexOf(keep) : -1;
        if (_addPose < 0) _addPose = Math.Max(0, _poseIds.FindIndex(id => id.StartsWith("Atk_", StringComparison.Ordinal)));
        _addLegs = keepLegs != null ? _poseIds.IndexOf(keepLegs) : -1;
    }

    private string AddPoseId => _addPose >= 0 && _addPose < _poseIds.Count ? _poseIds[_addPose] : string.Empty;
    private string AddLegsId => _addLegs >= 0 && _addLegs < _poseIds.Count ? _poseIds[_addLegs] : string.Empty;

    /// <summary>A free node name for a pose: its id without the "Atk_" prefix, numbered if taken.</summary>
    private string SuggestName(CombatWeaponPrototype w, string poseId)
    {
        string baseName = poseId.StartsWith("Atk_", StringComparison.Ordinal) ? poseId[4..] : poseId;
        if (baseName.Length == 0) baseName = "Pose";
        string name = baseName;
        for (int i = 2; w.PoseNode(name) != null; i++) name = baseName + i;
        return name;
    }

    /// <summary>
    /// Adds a pose node (tests and the Add pose button): <paramref name="poseId"/> on the upper body, <paramref name="legsId"/>
    /// on the legs (empty: none), the stage, a name (empty: suggested) and the time into it. Linked from the picked start pose
    /// when there is one, and picked as the end pose.
    /// </summary>
    public bool AddPose(string poseId, PoseStage stage, string? name = null, string? legsId = null, float time = 0.2f)
    {
        var w = EditableWeapon(out string why);
        if (w == null) { SetStatus(why); return false; }
        if (Proto.TryIndex<PosePrototype>(poseId) == null) { SetStatus($"No saved pose '{poseId}'."); return false; }
        if (!string.IsNullOrEmpty(legsId) && Proto.TryIndex<PosePrototype>(legsId) == null) { SetStatus($"No saved pose '{legsId}'."); return false; }
        name = string.IsNullOrWhiteSpace(name) ? SuggestName(w, poseId) : name.Trim();
        if (!PoseAuthoring.IsValidPoseId(name)) { SetStatus("Pose names may use letters, digits, '_', '-' and '.'."); return false; }
        if (w.PoseNode(name) != null) { SetStatus($"There is already a pose called {name}."); return false; }

        var from = _from >= 0 && _from < _graph.Nodes.Count ? _graph.Nodes[_from].Move : null;
        var node = new AttackDefinition
        {
            Name = name,
            Pose = poseId,
            Legs = string.IsNullOrEmpty(legsId) ? default : legsId,
            Stage = stage,
            Time = MathF.Max(MinTime, time),
            Hold = stage is PoseStage.Windup or PoseStage.Guard ? 0f : 0.06f,
            ReturnTo = CombatWeaponPrototype.DefaultGuardName,
            Next = new List<string>(),
        };
        if (stage == PoseStage.Strike && from is { Stage: PoseStage.Strike }) CopyStrike(from, node);
        else if (from != null && stage != PoseStage.Guard) { node.Input = from.Input; node.Limb = from.Limb; }
        w.PoseGraph.Add(node);
        // Another guard: a strike (or recovery pose) picked as the start settles into it when nothing is pressed, and the
        // fighter is in that guard from then on. Fighters start in one of the guards at random.
        if (stage == PoseStage.Guard) { if (from is { Stage: PoseStage.Strike or PoseStage.Recovery }) from.ReturnTo = name; }
        else if (from != null && !from.Next.Contains(name)) from.Next.Add(name);

        _addName = string.Empty;
        SetText(_addNameInput, string.Empty);
        Edited($"Added {name} ({stage}, {poseId}{(string.IsNullOrEmpty(legsId) ? "" : " + " + legsId)}){(from != null ? $" after {from.Name}" : "")}.");
        _to = _graph.Node(name)?.Index ?? _to;
        RebuildPath(play: true);
        return true;
    }

    /// <summary>A strike's combat settings (what it hits with, where, how hard), for a new strike added after it.</summary>
    private static void CopyStrike(AttackDefinition src, AttackDefinition dst)
    {
        dst.Input = src.Input; dst.Direction = src.Direction; dst.Limb = src.Limb; dst.Aim = src.Aim; dst.Height = src.Height;
        dst.SpeedScale = src.SpeedScale; dst.DamageScale = src.DamageScale; dst.Lunge = src.Lunge; dst.Power = src.Power;
        dst.BindTime = src.BindTime; dst.BodyShare = src.BodyShare; dst.MinRange = src.MinRange; dst.MaxRange = src.MaxRange;
        dst.Hold = src.Hold;
    }

    /// <summary>Removes a pose node and every connection to it (not the guard).</summary>
    public bool RemovePose(string name)
    {
        var w = EditableWeapon(out string why);
        if (w == null) { SetStatus(why); return false; }
        var node = w.PoseNode(name);
        if (node == null) { SetStatus($"No pose called {name}."); return false; }
        if (node.Stage == PoseStage.Guard && w.GuardIndices().Count() <= 1) { SetStatus("The last guard can't be removed."); return false; }
        w.PoseGraph.Remove(node);
        foreach (var n in w.PoseGraph)
        {
            n.Next.RemoveAll(x => x == name);
            n.Times?.Remove(name);
            if (n.Times is { Count: 0 }) n.Times = null;
            if (n.ReturnTo == name) n.ReturnTo = CombatWeaponPrototype.DefaultGuardName;
        }
        if (_to >= 0 && _graph.Nodes[_to].Name == name) _to = -1;
        if (_from >= 0 && _graph.Nodes[_from].Name == name) _from = _graph.Stance;
        Edited($"Removed the pose {name} and its connections.");
        return true;
    }

    private bool HandleNodes(string action, string text)
    {
        int n = _poseIds.Count;
        switch (action)
        {
            case "pg:add-pose-prev":
            case "pg:add-pose-next":
                RefreshPoseIds();
                if (n > 0) _addPose = (_addPose + (action.EndsWith("next") ? 1 : -1) + n) % n;
                return true;
            case "pg:add-legs-prev":
            case "pg:add-legs-next":
                RefreshPoseIds();
                // Steps through "(none)" too.
                if (n > 0) _addLegs = ((_addLegs + 1 + (action.EndsWith("next") ? 1 : -1) + n + 1) % (n + 1)) - 1;
                return true;
            case "pg:add-stage":
                _addStage = (_addStage + 1) % AddStages.Length;
                return true;
            case "pg:add-name":
                _addName = text.Trim();
                return true;
            case "pg:add":
            {
                string name = _addName.Length > 0 ? _addName : GetText(_addNameInput).Trim();
                AddPose(AddPoseId, AddStages[_addStage], name, AddLegsId);
                return true;
            }
            case "pg:remove-pose":
                if (_to < 0) SetStatus("Pick the pose to remove as the end pose (Shift+click).");
                else RemovePose(_graph.Nodes[_to].Name);
                return true;
        }
        return false;
    }

    private void RefreshNodesUi()
    {
        SetText(_addPoseLabel, AddPoseId.Length > 0 ? AddPoseId : "(no poses)");
        SetText(_addLegsLabel, AddLegsId.Length > 0 ? AddLegsId : "(no legs pose)");
        SetText(_addStageLabel, AddStages[_addStage].ToString());
    }
}
