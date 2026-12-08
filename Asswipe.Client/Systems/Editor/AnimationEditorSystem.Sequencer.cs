using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The Animation Editor's sequencer (right-hand panel): builds a <see cref="PoseChainPrototype"/> from saved poses, where
/// every step carries its own travel duration and hold, reorders and retimes the steps, previews the chain on the rig
/// forward or reversed (backstepping) through <see cref="PoseChainPlayerComponent"/>, and saves it to
/// <c>Assets/Prototypes/PoseChains/&lt;id&gt;.yml</c>, registering it so running rigs use it at once.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    [Dependency] private PoseChainSystem _chains = default!;

    private const float DurationStep = 0.05f;

    private Entity _seqChainLabel = Entity.Null, _seqIdInput = Entity.Null, _seqInfo = Entity.Null, _seqList = Entity.Null,
        _seqDur = Entity.Null, _seqHold = Entity.Null, _seqEase = Entity.Null, _seqReturn = Entity.Null, _seqLoop = Entity.Null,
        _seqTimeline = Entity.Null;
    private readonly List<Entity> _stepRows = new();
    private readonly List<string> _chainIds = new();
    private int _chainIndex = -1;

    /// <summary>The chain being edited (a copy until saved).</summary>
    public PoseChainPrototype Sequence { get; private set; } = new() { ID = "NewChain", Skeleton = DefaultPrototype };
    public int SelectedStep { get; private set; } = -1;
    public bool SequenceLoop => Sequence.Loop;
    /// <summary>The preview skeleton is built and evaluated (tests).</summary>
    public bool RigReady => _rigReady;

    private void AttachSequencer(Entity root)
    {
        _seqChainLabel = Proto.FindWidget(root, "SeqChainLabel");
        _seqIdInput = Proto.FindWidget(root, "SeqIdInput");
        _seqInfo = Proto.FindWidget(root, "SeqInfoLabel");
        _seqList = Proto.FindWidget(root, "SeqStepList");
        _seqDur = Proto.FindWidget(root, "SeqDurLabel");
        _seqHold = Proto.FindWidget(root, "SeqHoldLabel");
        _seqEase = Proto.FindWidget(root, "SeqEaseButton");
        _seqReturn = Proto.FindWidget(root, "SeqReturnLabel");
        _seqLoop = Proto.FindWidget(root, "SeqLoopButton");
        _seqTimeline = Proto.FindWidget(root, "SeqTimeline");
        RefreshChainList();
    }

    private void DetachSequencer()
    {
        _seqChainLabel = _seqIdInput = _seqInfo = _seqList = _seqDur = _seqHold = _seqEase = _seqReturn = _seqLoop = _seqTimeline = Entity.Null;
        _stepRows.Clear();
    }

    private void RefreshChainList()
    {
        string? current = _chainIndex >= 0 && _chainIndex < _chainIds.Count ? _chainIds[_chainIndex] : null;
        _chainIds.Clear();
        _chainIds.AddRange(Proto.EnumeratePrototypes<PoseChainPrototype>().Select(c => c.ID).OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
        _chainIndex = current != null ? _chainIds.IndexOf(current) : -1;
        if (_chainIndex < 0 && _chainIds.Count > 0) _chainIndex = 0;
    }

    private bool HasStep => SelectedStep >= 0 && SelectedStep < Sequence.Steps.Count;

    /// <summary>Handles every <c>anim:seq-*</c> action (buttons, console and tests).</summary>
    private void HandleSequencer(string action, Entity widget, string text)
    {
        switch (action)
        {
            case "anim:seq-prev":
            case "anim:seq-next":
                RefreshChainList();
                if (_chainIds.Count == 0) break;
                _chainIndex = (_chainIndex + (action.EndsWith("next") ? 1 : -1) + _chainIds.Count) % _chainIds.Count;
                break;

            case "anim:seq-load":
            {
                RefreshChainList();
                string id = text.Length > 0 ? text : _chainIndex >= 0 && _chainIndex < _chainIds.Count ? _chainIds[_chainIndex] : string.Empty;
                var chain = id.Length > 0 ? Proto.TryIndex<PoseChainPrototype>(id) : null;
                if (chain == null) { SetStatus($"No pose chain '{id}'."); break; }
                StopSequence();
                Sequence = PoseChainAuthoring.Clone(chain);
                SelectedStep = Sequence.Steps.Count > 0 ? 0 : -1;
                SetText(_seqIdInput, Sequence.ID);
                SetStatus($"Loaded chain '{id}': {Sequence.Steps.Count} steps, {Sequence.Length:0.00} s.");
                break;
            }

            case "anim:seq-new":
            {
                string id = (text.Length > 0 ? text : GetText(_seqIdInput)).Trim();
                if (!PoseAuthoring.IsValidPoseId(id)) id = "NewChain";
                StopSequence();
                Sequence = new PoseChainPrototype { ID = id, Skeleton = _previewPrototype.Length > 0 ? _previewPrototype : DefaultPrototype };
                SelectedStep = -1;
                SetStatus($"New chain '{id}'. Pick a pose above and press + Pose to add steps.");
                break;
            }

            case "anim:seq-id":
            {
                string id = (text.Length > 0 ? text : GetText(_seqIdInput)).Trim();
                if (!PoseAuthoring.IsValidPoseId(id)) { SetStatus("Chain ids may use letters, digits, '_', '-' and '.'."); break; }
                Sequence.ID = id;
                SetStatus($"Chain renamed to '{id}' (Save chain writes it).");
                break;
            }

            case "anim:seq-select":
                if (widget.IsAlive() && widget.Has<ListRowComponent>()) SelectStep(widget.Get<ListRowComponent>().Index);
                break;

            case "anim:seq-add":
            {
                string? pose = text.Length > 0 ? text : _poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : null;
                if (pose == null) { SetStatus("Pick a pose in the Pose section first."); break; }
                int at = HasStep ? SelectedStep + 1 : Sequence.Steps.Count;
                Sequence.Steps.Insert(at, new PoseChainStep { Pose = pose, Duration = 0.3f });
                SelectedStep = at;
                SetStatus($"Step {at + 1}: '{pose}' over 0.30 s.");
                break;
            }

            case "anim:seq-remove":
                if (!HasStep) break;
                Sequence.Steps.RemoveAt(SelectedStep);
                SelectedStep = Math.Min(SelectedStep, Sequence.Steps.Count - 1);
                break;

            case "anim:seq-up":
            case "anim:seq-down":
            {
                if (!HasStep) break;
                int to = SelectedStep + (action.EndsWith("up") ? -1 : 1);
                if (to < 0 || to >= Sequence.Steps.Count) break;
                (Sequence.Steps[SelectedStep], Sequence.Steps[to]) = (Sequence.Steps[to], Sequence.Steps[SelectedStep]);
                SelectedStep = to;
                break;
            }

            case "anim:seq-dur-dec":
            case "anim:seq-dur-inc":
                if (HasStep) Sequence.Steps[SelectedStep].Duration = Step(Sequence.Steps[SelectedStep].Duration, action.EndsWith("inc"), 0.01f);
                break;

            case "anim:seq-hold-dec":
            case "anim:seq-hold-inc":
                if (HasStep) Sequence.Steps[SelectedStep].Hold = Step(Sequence.Steps[SelectedStep].Hold, action.EndsWith("inc"), 0f);
                break;

            case "anim:seq-ret-dec":
            case "anim:seq-ret-inc":
                Sequence.Return = Step(Sequence.Return, action.EndsWith("inc"), 0f);
                break;

            case "anim:seq-ease":
                if (HasStep)
                {
                    var step = Sequence.Steps[SelectedStep];
                    step.Ease = (StepEase)(((int)step.Ease + 1) % 5);
                }
                break;

            case "anim:seq-loop":
                Sequence.Loop = !Sequence.Loop;
                break;

            case "anim:seq-play":
                PlaySequence(reverse: false);
                break;

            case "anim:seq-reverse":
                PlaySequence(reverse: true);
                break;

            case "anim:seq-stop":
                StopSequence();
                SetStatus("Sequence stopped.");
                break;

            case "anim:seq-save":
                SaveSequence(text.Length > 0 ? text : GetText(_seqIdInput).Trim());
                break;
        }
    }

    /// <summary>Sets a step's travel duration and hold directly (console, tests).</summary>
    public void SetStepTiming(int index, float duration, float hold = 0f)
    {
        if (index < 0 || index >= Sequence.Steps.Count) return;
        Sequence.Steps[index].Duration = MathF.Max(0.01f, duration);
        Sequence.Steps[index].Hold = MathF.Max(0f, hold);
        _uiDirty = true;
    }

    public void SelectStep(int index)
    {
        SelectedStep = index >= 0 && index < Sequence.Steps.Count ? index : -1;
        _uiDirty = true;
    }

    private static float Step(float value, bool up, float min) => MathF.Max(min, MathF.Round((value + (up ? DurationStep : -DurationStep)) * 100f) / 100f);

    private void PlaySequence(bool reverse)
    {
        if (!SkeletonHierarchy.IsAlive(_preview)) { SetStatus("No preview to play the chain on."); return; }
        if (Sequence.Steps.Count == 0) { SetStatus("The chain has no steps."); return; }
        var player = new PoseChainPlayerComponent { Inline = Sequence, Reverse = reverse, Loop = Sequence.Loop, Playing = true, Time = 0f };
        if (_preview.Has<PoseChainPlayerComponent>()) _preview.Get<PoseChainPlayerComponent>() = player;
        else AddComponent(_preview, player);
        SetStatus($"Playing '{Sequence.ID}' {(reverse ? "in reverse" : "forward")} ({Sequence.Length:0.00} s{(Sequence.Loop ? ", looping" : "")}).");
    }

    private void StopSequence()
    {
        if (SkeletonHierarchy.IsAlive(_preview) && _preview.Has<PoseChainPlayerComponent>())
        {
            ref var p = ref _preview.Get<PoseChainPlayerComponent>();
            p.Playing = false;
            p.Finished = true;
        }
    }

    /// <summary>Whether the preview is playing the sequence, and where (tests, timeline).</summary>
    public (bool Playing, bool Reverse, float Time, int From, int To, float Weight) SequencePlayback
    {
        get
        {
            if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<PoseChainPlayerComponent>()) return default;
            var p = _preview.Get<PoseChainPlayerComponent>();
            var s = _chains.LastSample.TryGetValue(_preview, out var last) ? last : default;
            return (p.Playing, p.Reverse, p.Time, s.From, s.To, s.Weight);
        }
    }

    private void SaveSequence(string id)
    {
        if (PoseAuthoring.IsValidPoseId(id)) Sequence.ID = id;
        if (Sequence.Steps.Count == 0) { SetStatus("Nothing to save: the chain has no steps."); return; }
        try
        {
            var saved = PoseChainAuthoring.Clone(Sequence);
            string sourcePath = PoseChainAuthoring.Save(saved, PoseAuthoring.ResolveSourcePrototypesDirectory());
            string runtimeDir = Path.GetFullPath("Assets/Prototypes");
            if (Directory.Exists(runtimeDir) && !string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(sourcePath)), runtimeDir, StringComparison.Ordinal))
                PoseChainAuthoring.Save(saved, runtimeDir);
            Proto.RegisterDataPrototype(saved);
            RefreshChainList();
            _chainIndex = _chainIds.IndexOf(saved.ID);
            SetStatus($"Saved chain '{saved.ID}' ({saved.Steps.Count} steps, {saved.Length:0.00} s) to {sourcePath}");
        }
        catch (Exception ex)
        {
            LogError($"Saving chain '{Sequence.ID}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    private void SuspendEffectorIk()
    {
        if (!_preview.Has<Asswipe.Shared.Components.IK.FabrikChainSourceComponent>()) return;
        ref var source = ref _preview.Get<Asswipe.Shared.Components.IK.FabrikChainSourceComponent>();
        if (source.Chains is { Count: > 0 }) source.Chains = new List<Asswipe.Shared.Components.IK.FabrikChainSpec>();
        _chainsDirty = true; // rebuilt from the effectors once playback stops
    }

    /// <summary>Timeline readout while playing (every frame; cheap).</summary>
    private void UpdateSequencer()
    {
        if (!_seqTimeline.IsAlive()) return;
        var pb = SequencePlayback;
        float total = Sequence.Length;
        if (!pb.Playing) { SetText(_seqTimeline, $"{total:0.00} s total"); return; }
        const int width = 20;
        float t = total > 1e-4f ? (pb.Time % (total + 1e-6f)) / total : 0f;
        if (pb.Reverse) t = 1f - t;
        int head = Math.Clamp((int)(t * width), 0, width - 1);
        string bar = new string('-', head) + "|" + new string('-', width - 1 - head);
        string at = pb.To >= 0 ? $"-> {pb.To + 1}" : "out";
        SetText(_seqTimeline, $"{(pb.Reverse ? "<<" : ">>")} [{bar}] {at}");
    }

    private void RefreshSequencerUi()
    {
        SetText(_seqChainLabel, _chainIndex >= 0 && _chainIndex < _chainIds.Count ? _chainIds[_chainIndex] : "(no chains)");
        SetText(_seqInfo, $"{Sequence.ID}: {Sequence.Steps.Count} steps, {Sequence.Length:0.00} s");
        if (HasStep)
        {
            var step = Sequence.Steps[SelectedStep];
            SetText(_seqDur, $"in {step.Duration:0.00} s");
            SetText(_seqHold, $"hold {step.Hold:0.00} s");
            SetText(_seqEase, $"Ease: {step.Ease}");
        }
        else
        {
            SetText(_seqDur, "in -");
            SetText(_seqHold, "hold -");
            SetText(_seqEase, "Ease: -");
        }
        SetText(_seqReturn, $"out {Sequence.Return:0.00} s");
        SetText(_seqLoop, Sequence.Loop ? "Loop on" : "Loop off");

        while (_stepRows.Count < Sequence.Steps.Count && _seqList.IsAlive())
        {
            Entity row = Proto.SpawnWidget("AnimEditorStepRow", parent: _seqList);
            if (row == Entity.Null) break;
            _stepRows.Add(row);
        }
        for (int i = 0; i < _stepRows.Count; i++)
        {
            Entity row = _stepRows[i];
            if (!row.IsAlive()) continue;
            bool used = i < Sequence.Steps.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;
            var step = Sequence.Steps[i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = step.Pose.Id ?? string.Empty;
            listRow.Selected = i == SelectedStep;
            row.Get<WidgetStateColorsComponent>().Normal = listRow.Selected ? RowSelected : RowNormal;
            SetText(Proto.FindWidget(row, "StepPoseCell"), $"{i + 1}. {step.Pose.Id}");
            SetText(Proto.FindWidget(row, "StepTimeCell"), $"{step.Duration:0.00}s{(step.Hold > 0f ? $" +{step.Hold:0.00}" : "")} {(step.Ease == StepEase.Smooth ? "" : step.Ease.ToString())}");
        }
    }
}
