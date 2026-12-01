using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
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

    [ObservableProperty] private string _prototypeToSpawn = string.Empty;
    public PrototypePreviewSpawnerSystem? PrototypeSpawner { get; set; }
    public ObservableCollection<IKChainEditItem> IKChains { get; } = new();

    private bool TryEnsureSpawner(out PrototypePreviewSpawnerSystem? spawner)
    {
        if (PrototypeSpawner != null)
        {
            spawner = PrototypeSpawner;
            return true;
        }

        if (IoCManager.TryResolve<PrototypePreviewSpawnerSystem>() is PrototypePreviewSpawnerSystem resolved)
        {
            PrototypeSpawner = resolved;
            spawner = resolved;
            return true;
        }

        spawner = null;
        StatusText = "No prototype spawner attached.";
        return false;
    }

    [RelayCommand]
    private void SpawnPrototypeInViewer()
    {
        if (!TryEnsureSpawner(out var spawner) || spawner == null)
            return;

        PreviewRootEntity = spawner.ClearAndSpawn(PrototypeToSpawn);
        if (!spawner.IsEntityAlive(PreviewRootEntity))
        {
            StatusText = $"Cleared world; prototype '{PrototypeToSpawn}' not spawned.";
            return;
        }

        // Populate bone rows if none exist yet while preserving any manual edits
        var bones = spawner.CollectBoneNames(PreviewRootEntity);
        foreach (string boneName in bones)
        {
            if (EditableBones.All(b => b.BoneName != boneName))
                EditableBones.Add(new BoneEditItem { BoneName = boneName });
        }

        ApplyCurrentPreviewPose();
        StatusText = $"Spawned prototype '{PrototypeToSpawn}' ({bones.Count} bones detected).";
    }

    [RelayCommand]
    private void AddIKChain()
    {
        IKChains.Add(new IKChainEditItem());
    }

    [RelayCommand]
    private void RemoveIKChain(IKChainEditItem? item)
    {
        if (item != null)
            IKChains.Remove(item);
    }

    [RelayCommand]
    private void ExecuteIK()
    {
        if (!TryEnsureSpawner(out var spawner) || spawner == null)
            return;

        if (!spawner.IsEntityAlive(PreviewRootEntity))
        {
            StatusText = "No active preview entity to solve IK on.";
            return;
        }

        // Push current pose edits to the rig before IK solves
        ApplyCurrentPreviewPose();

        var chains = IKChains.Select(c => c.ToChainData()).ToList();
        if (!spawner.ApplyIKSetup(PreviewRootEntity, chains))
        {
            StatusText = "Failed to apply IK setup to preview entity.";
            return;
        }

        StatusText = $"Queued {chains.Count} IK chain(s) on preview entity.";
    }

    [RelayCommand]
    private void BakeSolvedTransformsToPose()
    {
        if (!TryEnsureSpawner(out var spawner) || spawner == null)
            return;

        if (!spawner.IsEntityAlive(PreviewRootEntity))
        {
            StatusText = "No preview entity available to bake from.";
            return;
        }

        var liveBoneTransforms = spawner.CaptureBoneTransforms(PreviewRootEntity);

        foreach (var kvp in liveBoneTransforms)
        {
            var existing = EditableBones.FirstOrDefault(b => b.BoneName == kvp.Key);
            var (pos, scale) = kvp.Value;
            if (existing != null)
            {
                existing.PosX = pos.X;
                existing.PosY = pos.Y;
                existing.PosZ = pos.Z;
                existing.ScaleX = scale.X;
                existing.ScaleY = scale.Y;
                existing.ScaleZ = scale.Z;
            }
            else
            {
                EditableBones.Add(new BoneEditItem
                {
                    BoneName = kvp.Key,
                    PosX = pos.X,
                    PosY = pos.Y,
                    PosZ = pos.Z,
                    ScaleX = scale.X,
                    ScaleY = scale.Y,
                    ScaleZ = scale.Z
                });
            }
        }

        CommitCurrentBoneEditsToAsset();
        StatusText = $"Baked {liveBoneTransforms.Count} solved bone transform(s) into pose '{SelectedPoseName}'.";
    }
    private void HookBoneItem(BoneEditItem item)
    {
        item.PropertyChanged += (_, _) => ApplyCurrentPreviewPose();
    }

    public void ApplyCurrentPreviewPose()
    {
        if (!TryEnsureSpawner(out var spawner) || spawner == null)
            return;

        if (!spawner.IsEntityAlive(PreviewRootEntity))
            return;

        var entries = EditableBones.Select(b =>
        {
            var (_, tr) = b.ToBoneEntry();
            return (
                b.BoneName,
                new Vector3((float)tr.Position.X, (float)tr.Position.Y, (float)tr.Position.Z),
                new Quaternion((float)tr.Rotation.X, (float)tr.Rotation.Y, (float)tr.Rotation.Z, (float)tr.Rotation.W),
                new Vector3((float)tr.Scale.X, (float)tr.Scale.Y, (float)tr.Scale.Z)
            );
        });

        spawner.ApplyPoseToEntity(PreviewRootEntity, entries);
    }

    [RelayCommand]
    private void EnsurePreviewRigEnvironment()
    {
        if (!TryEnsureSpawner(out var spawner) || spawner == null)
            return;

        spawner.EnsurePreviewLightingAndCamera();
        StatusText = "Preview camera and sun light ready.";
    }
}