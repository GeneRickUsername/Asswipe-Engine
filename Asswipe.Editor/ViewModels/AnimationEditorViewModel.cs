using System;
using System.Collections.ObjectModel;
using System.Linq;
using Arch.Core;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Definitions.Animation;
using Asswipe.Shared.YAML;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Asswipe.Editor.ViewModels;

public partial class AnimationEditorViewModel : ObservableObject, IEditorToolViewModel
{
    public string EditorId => "animation";
    public string EditorTitle => "Animation Editor";
    public string EditorDescription => "Inspect and edit skeletal rigs, bones, and poses";

    private readonly AnimationGraphRepository _repository = new();
    private string? _previousPoseName;

    [ObservableProperty] private string _relativeFilePath = "folder3/proto.yml";
    [ObservableProperty] private string _graphId = "humanoid_locomotion";
    [ObservableProperty] private string _entryPose = "Idle";
    [ObservableProperty] private string _newPoseName = "Walk_Contact";
    [ObservableProperty] private float _selectedPoseBlendDuration = 0.15f;
    [ObservableProperty] private string _statusText = "Ready";

    [ObservableProperty] private string? _selectedPoseName;
    [ObservableProperty] private BoneEditItem? _selectedBone;

    public ObservableCollection<string> PoseNames { get; } = new() { "Idle" };
    public ObservableCollection<BoneEditItem> EditableBones { get; } = new();
    public ObservableCollection<AnimationGraphTransition> ActiveTransitions { get; } = new();

    private AnimationPoseGraphAsset _asset = new()
    {
        Id = "humanoid_locomotion",
        EntryPose = "Idle",
        Poses = { new PoseDefinition { Name = "Idle", BlendDuration = 0.15f } },
        Nodes = { new AnimationGraphNode { PoseName = "Idle", PhaseSpeed = 1f } }
    };

    public Entity PreviewRootEntity { get; set; } = Entity.Null;
    public AnimationEvaluationSystem? EvaluationSystem { get; set; }

    partial void OnSelectedPoseNameChanging(string? oldValue, string? newValue)
    {
        if (!string.IsNullOrWhiteSpace(oldValue))
            CommitPoseEdits(oldValue);
    }

    partial void OnSelectedPoseNameChanged(string? value)
    {
        _previousPoseName = value;
        EditableBones.Clear();
        ActiveTransitions.Clear();

        if (string.IsNullOrWhiteSpace(value)) return;

        var pose = _asset.Poses.FirstOrDefault(p => p.Name == value);
        if (pose == null) return;

        SelectedPoseBlendDuration = pose.BlendDuration;
        foreach (var entry in pose.Bones)
        {
            EditableBones.Add(BoneEditItem.FromBoneEntry(entry));
        }

        var node = _asset.Nodes.FirstOrDefault(n => n.PoseName == value);
        if (node != null)
        {
            foreach (var t in node.Transitions)
                ActiveTransitions.Add(t);
        }
    }

    [RelayCommand]
    private void AddOrCapturePose()
    {
        if (string.IsNullOrWhiteSpace(NewPoseName)) return;

        CommitCurrentBoneEditsToAsset();

        PoseDefinition pose = (PreviewRootEntity != Entity.Null && EvaluationSystem != null)
            ? EvaluationSystem.CaptureCurrentSnapshot(PreviewRootEntity, NewPoseName, SelectedPoseBlendDuration)
            : new PoseDefinition { Name = NewPoseName, BlendDuration = SelectedPoseBlendDuration };

        int existingIdx = _asset.Poses.FindIndex(p => p.Name == NewPoseName);
        if (existingIdx >= 0)
            _asset.Poses[existingIdx] = pose;
        else
        {
            _asset.Poses.Add(pose);
            _asset.Nodes.Add(new AnimationGraphNode { PoseName = NewPoseName, PhaseSpeed = 1f });
            PoseNames.Add(NewPoseName);
        }

        SelectedPoseName = NewPoseName;
        StatusText = $"Captured pose '{NewPoseName}'.";
    }

    [RelayCommand]
    private void RemovePose()
    {
        string? targetName = SelectedPoseName ?? _previousPoseName;
        if (string.IsNullOrWhiteSpace(targetName)) return;

        if (PoseNames.Count <= 1)
        {
            StatusText = "At least one pose must remain in the graph.";
            return;
        }

        int index = PoseNames.IndexOf(targetName);
        _asset.Poses.RemoveAll(p => p.Name == targetName);
        _asset.Nodes.RemoveAll(n => n.PoseName == targetName);
        PoseNames.Remove(targetName);

        if (string.Equals(EntryPose, targetName, StringComparison.OrdinalIgnoreCase))
            EntryPose = PoseNames.FirstOrDefault() ?? string.Empty;

        string? nextSelection = PoseNames.Count > 0
            ? PoseNames[Math.Clamp(index, 0, PoseNames.Count - 1)]
            : null;

        _previousPoseName = null;
        SelectedPoseName = nextSelection;
        StatusText = $"Removed pose '{targetName}'.";
    }

    [RelayCommand]
    private void AddBoneRow()
    {
        var item = new BoneEditItem { BoneName = $"Bone_{EditableBones.Count + 1}" };
        EditableBones.Add(item);
        SelectedBone = item;
        CommitCurrentBoneEditsToAsset();
    }

    [RelayCommand]
    private void SaveGraph()
    {
        try
        {
            CommitCurrentBoneEditsToAsset();
            _asset.Id = GraphId;
            _asset.EntryPose = EntryPose;

            string savedPath = _repository.Save(RelativeFilePath, _asset);
            StatusText = $"Saved to {savedPath}";
        }
        catch (Exception ex)
        {
            StatusText = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void LoadGraph()
    {
        try
        {
            _previousPoseName = null;
            SelectedPoseName = null;

            _asset = _repository.Load(RelativeFilePath);
            GraphId = _asset.Id;
            EntryPose = _asset.EntryPose;

            PoseNames.Clear();
            foreach (var p in _asset.Poses)
                PoseNames.Add(p.Name);

            SelectedPoseName = PoseNames.FirstOrDefault();
            StatusText = $"Loaded '{RelativeFilePath}'";
        }
        catch (Exception ex)
        {
            StatusText = $"Load failed: {ex.Message}";
        }
    }

    private void CommitCurrentBoneEditsToAsset()
    {
        string? poseName = SelectedPoseName ?? _previousPoseName;
        if (!string.IsNullOrWhiteSpace(poseName))
            CommitPoseEdits(poseName);
    }

    private void CommitPoseEdits(string poseName)
    {
        var pose = _asset.Poses.FirstOrDefault(p => p.Name == poseName);
        if (pose == null) return;

        pose.BlendDuration = SelectedPoseBlendDuration;
        pose.Bones.Clear();
        foreach (var b in EditableBones)
            pose.Bones.Add(b.ToBoneEntry());
    }
}