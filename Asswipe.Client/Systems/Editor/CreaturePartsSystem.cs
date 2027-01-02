using Asswipe.Shared.Editor;
using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "CreatureParts" screen (Creature Editor > Body parts): puts body parts on a creature with the mouse, and moves,
/// turns and sizes them with the <see cref="TransformGizmo"/>. The skin joins again after every change
/// (<see cref="CreatureAssembly"/>), and a part that can't be joined shows as a red line of bones.
///
/// <para>Save writes the parts into the creature, or makes a new creature under another name.</para>
/// Runs at Main / -60 like the other editors.
/// </summary>
public sealed class CreaturePartsSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private CreatureEditorSystem _organEditor = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "CreatureParts";
    private static readonly Vector3D<double> StagePlace = new(0.0, 5800.0, 0.0);

    private static readonly Vector4 PartColor = new(0.35f, 0.85f, 1f, 0.6f);
    private static readonly Vector4 SelectedColor = new(1f, 0.78f, 0.25f, 1f);
    private static readonly Vector4 ProblemColor = new(1f, 0.3f, 0.25f, 0.95f);
    private static readonly Vector4 GhostColor = new(0.4f, 1f, 0.5f, 0.9f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private EditorDropdowns _drops = null!;
    private PropertyTable _table = null!;
    private Entity _propTable = Entity.Null;
    private readonly List<PropertyTable.Row> _rows = new();
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private readonly Dictionary<string, Entity> _widgets = new();
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private readonly List<string> _creatures = new(), _kinds = new(), _boneNames = new();
    private CreatureEditorRulesPrototype _rules = new();
    private CreatureAssembly _assembly = null!;
    /// <summary>The part that is picked. Null: the body.</summary>
    private CreatureJoint? _selected;
    private readonly ClayHandles _handles = new();
    private readonly List<Vector3D<double>> _clay = new();
    private int _property, _kind, _version;
    /// <summary>The mesh that the preview is about to take, held so that it isn't thrown away before.</summary>
    private uint? _held;
    private uint? _heldFur;
    private uint? _heldHair;
    private bool _shown = true, _changed, _uiStale = true;
    /// <summary>0 = off (normal part picking), 1 = Grow fur brush, 2 = Trim/shave fur brush.</summary>
    public int FurBrushMode { get; set; }
    private string _status = string.Empty;

    /// <summary>The part that the next click in the view puts on. It is off the creature until then.</summary>
    private CreatureJoint? _placing;
    /// <summary>Where that part was, to put it back. Null: it is new.</summary>
    private int? _tookFrom;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, ScaleAxes = 0 };
    public CreatureAssembly Assembly => _assembly;
    public CreatureJoint? Selected => _selected;
    public EditorViewport View => _view;
    public bool Placing => _placing != null;
    public bool Changed => _changed;
    /// <summary>The creature is being tried out (<see cref="CreatureTrySystem"/>). Working on it sets this back.</summary>
    public bool Trying { get; set; }
    public string StatusText => _status;
    /// <summary>The creature on the stage has every change.</summary>
    public bool Settled => _assembly.Settled && _assembly.Last != null && _shown && _held == null;

    public override void RegisterSystem()
    {
        _assembly = new CreatureAssembly(Proto, path => _meshes.ReadFile(path));
        _view = new EditorViewport(this, Proto, StagePlace, "EditorOverlayDot");
        _drops = new EditorDropdowns(Proto, _interaction, "part");
        _table = new PropertyTable(Proto, _interaction, "part", visibleRows: 4, nameWidth: 190f, valueWidth: 92f);
        _drops.Add("creature", "CreatureLabel", () => _creatures, () => _creatures.IndexOf(_view.PreviewPrototype), i => _leaveGuard.Switch(_changed, _creatures[i], SetStatus, LoadCreature));
        _drops.Add("joint", "JointLabel", () => _assembly.Joints.Select(Describe).ToList(), () => Index, i => Select(_assembly.Joints[i]));
        _drops.Add("kind", "KindLabel", () => _kinds, () => _kind, i => _kind = i);
        _drops.Add("bone", "BoneLabel", () => _boneNames, () => _boneNames.IndexOf(_selected?.Bone ?? string.Empty), i => MoveToBone(_boneNames[i]));
    }

    private int Index => _selected == null ? -1 : _assembly.Joints.IndexOf(_selected);

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null || _view.Preview != Entity.Null) Detach();
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.TryDequeue(out var next)) Handle(next.Action, next.Widget, next.Text);

        Build();
        _view.UpdateCamera(blockMouse: Gizmo.Dragging || _handles.HasMouse);
        if (!Trying) UseMouse();
        Edits.Update(busy: _placing != null || _handles.HasMouse);
        Draw();
        Animate();
        if (_uiStale) RefreshUi();
        _drops.Sync();
        _table.Sync(_propTable, _rows, _property);
    }

    // =====================================================================================================
    // Opening and closing
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _widgets.Clear();
        foreach (string name in new[] { "StatusLabel", "CreatureLabel", "JointLabel", "KindLabel", "BoneLabel", "PlaceButton", "SpaceButton", "MirrorButton",
                     "SelectedLabel", "CreatureInput" })
            _widgets[name] = Proto.FindWidget(root, name);
        _drops.Attach(root);
        _propTable = Proto.FindWidget(root, "PropTable");

        _rules = Proto.TryIndex<CreatureEditorRulesPrototype>(CreatureEditorRulesPrototype.DefaultId) ?? new CreatureEditorRulesPrototype();
        (Gizmo.MoveSnap, Gizmo.RotateSnapDegrees, Gizmo.ScaleSnap, Gizmo.MinScale) = (_rules.PartMoveSnap, _rules.TurnSnap, _rules.PartSizeSnap, _rules.LeastPartSize);
        _kinds.Clear();
        _kinds.AddRange(Proto.EnumeratePrototypes<CreaturePartPrototype>().Select(p => p.ID).Order(StringComparer.OrdinalIgnoreCase));
        _kind = Math.Clamp(_kind, 0, Math.Max(0, _kinds.Count - 1));
        ListCreatures();
        _view.PlaceStage(StagePlace);
        _view.EnsureCamera();

        string wanted = _organEditor.OpensWith;
        if (_creatures.Count == 0) { SetStatus("There is no creature that is made of parts."); return; }
        LoadCreature(_creatures.Contains(wanted) ? wanted : _creatures[0]);
        if (!_creatures.Contains(wanted)) SetStatus($"{wanted} is one model. This is {_view.PreviewPrototype}, which is made of parts.");
    }

    private void Detach()
    {
        Release();
        _view.Close();
        _drops.Detach();
        _table.Detach();
        _widgets.Clear();
        _root = _overlay = Entity.Null;
        (_placing, _selected, _changed) = (null, null, false);
    }

    /// <summary>The entities whose mesh is a creature that is made of parts.</summary>
    private void ListCreatures()
    {
        _creatures.Clear();
        _creatures.AddRange(_view.MeshPrototypeIds().Where(id => CreatureOf(id) != null));
    }

    private CreaturePrototype? CreatureOf(string entity) =>
        CreatureMesh.IdIn(_view.PrototypeComponentField(entity, "LoadMesh", "meshPath") ?? string.Empty) is { } id ? Proto.TryIndex<CreaturePrototype>(id) : null;

    /// <summary>Puts a creature on the stage with the parts it was saved with. What wasn't saved is gone.</summary>
    public void LoadCreature(string id)
    {
        (_placing, _changed, _shown, _uiStale) = (null, false, true, true);
        Release();
        if (CreatureOf(id) is not { } creature) { SetStatus($"{id} is not made of parts."); return; }
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        // Only its skin is of use here, in the size the parts were made in.
        if (_view.Preview.Has<BodyComponent>()) RemoveComponent<BodyComponent>(_view.Preview);
        _view.Preview.Get<TransformComponent>().Scale = Vector3.One;

        _organEditor.OpensWith = id;
        _assembly.Load(creature);
        Edits.Reset();
        Select(_assembly.Joints.FirstOrDefault());
        SetText("CreatureInput", id);
        SetStatus($"{id} has {_assembly.Joints.Count} parts on its body.");
    }

    private void Build()
    {
        try
        {
            if (_assembly.Step())
            {
                _boneNames.Clear();
                _boneNames.AddRange(_assembly.Last!.Mesh.Skeleton!.BoneNames);
                (_shown, _uiStale) = (false, true);
            }
        }
        catch (Exception ex)
        {
            LogError($"Joining '{_view.PreviewPrototype}' failed: {ex.Message}");
            SetStatus($"It can't be made: {ex.Message}");
        }

        var preview = _view.Preview;
        if (!SkeletonHierarchy.IsAlive(preview) || preview.Has<LoadMeshComponent>()) return;
        ReleaseBodyHold();
        if (_shown || _assembly.Last is not { } last) return;
        // It gets loaded like any creature, only that this one is there already.
        string key = $"{CreatureMesh.Prefix}{_view.PreviewPrototype}#{++_version}";
        _held = _meshes.GetOrMake(key, () => last.Mesh);
        AddComponent(preview, new LoadMeshComponent { MeshPath = key });
        UpdatePreviewFur(preview, last, key);
        _shown = true;
    }

    private void UpdatePreviewFur(Entity preview, CreatureBuild last, string key)
    {
        ReleaseFur();
        var sources = new BoneSource[last.Owners.Length];
        for (int i = 0; i < last.Owners.Length; i++)
        {
            int jIdx = last.Owners[i] is { } j ? _assembly.Joints.IndexOf(j) : -1;
            sources[i] = new BoneSource(jIdx, string.Empty, string.Empty, false);
        }
        var (effFur, furMesh) = CreatureFurMesh.Build(_assembly.Creature, last.Mesh, sources);
        if (effFur != null && furMesh != null)
        {
            _heldFur = _meshes.GetOrMake(key + CreatureFurMesh.KeySuffix, () => furMesh);
            var fc = FurComponent.From(effFur, _heldFur.Value);
            if (preview.Has<FurComponent>()) preview.Get<FurComponent>() = fc;
            else AddComponent(preview, fc);
        }
        else if (preview.Has<FurComponent>())
        {
            RemoveComponent<FurComponent>(preview);
        }

        ReleaseHair();
        if (_assembly.Creature.Hair is { Active: true } hair && ProceduralHairCardMesh.Build(hair, last.Mesh) is { } hairMesh)
        {
            _heldHair = _meshes.GetOrMake(key + ProceduralHairCardMesh.KeySuffix, () => hairMesh);
            var hc = HairCardsComponent.From(hair, _heldHair.Value, ulong.MaxValue);
            if (preview.Has<HairCardsComponent>()) preview.Get<HairCardsComponent>() = hc;
            else AddComponent(preview, hc);
        }
        else if (preview.Has<HairCardsComponent>())
        {
            RemoveComponent<HairCardsComponent>(preview);
        }
    }

    private void ReleaseBodyHold()
    {
        if (_held is { } mesh) _meshes.UnloadMesh(mesh);
        _held = null;
    }

    private void ReleaseFur()
    {
        if (_heldFur is { } fur) _meshes.UnloadMesh(fur);
        _heldFur = null;
    }

    private void ReleaseHair()
    {
        if (_heldHair is { } hair) _meshes.UnloadMesh(hair);
        _heldHair = null;
    }

    private void Release()
    {
        ReleaseBodyHold();
        ReleaseFur();
        ReleaseHair();
    }

    // =====================================================================================================
    // Buttons
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("part:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_assembly.Creature], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        int at = Index;
        _assembly.Change((CreaturePrototype)was[0]!);
        Select(_assembly.Joints.ElementAtOrDefault(Math.Min(at, _assembly.Joints.Count - 1)));
        Touch();
        _changed = Edits.Changed;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(_changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("part:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiStale = true;
        Trying = false;
        if (_drops.TryHandle(action, widget, text)) return;
        if (_table.TryHandle(action, widget, text, _rows, out int row, out bool changed))
        {
            _property = row;
            if (changed) Touch();
            else if (action == _table.SetAction) SetStatus($"'{text}' is no number.");
            return;
        }
        switch (action)
        {
            case "part:space": Gizmo.Local = !Gizmo.Local; break;
            case "part:mirror" when (_placing ?? _selected) is { } joint: joint.Mirror = !joint.Mirror; Touch(); break;
            case "part:add": StartAdding(); break;
            case "part:place": StartPlacing(); break;
            case "part:copy" when _selected is { } like && _placing == null: Hold(CreatureAuthoring.Clone(like), null); break;
            case "part:remove": Remove(); break;
            case "part:body": Select(null); break;
            case "part:revert": LoadCreature(_view.PreviewPrototype); break;
            case "part:save": Save((text.Length > 0 ? text : GetText("CreatureInput")).Trim()); break;
        }
    }

    public void Select(CreatureJoint? joint)
    {
        _selected = joint;
        _rows.Clear();
        if (joint != null) _rows.AddRange(PartProperty.Of(joint, _rules));
        if (_assembly.Clay(joint) is { Count: > 0 } clay)
            _rows.AddRange(PartProperty.OfClay(clay.Count, i => _assembly.Clay(joint)[i], (i, radius) => _assembly.Shape(joint, i, _assembly.Clay(joint)[i].At, radius, _rules.LeastClay, _rules.MostClay)));
        _handles.Drop();
        _property = Math.Clamp(_property, 0, Math.Max(0, _rows.Count - 1));
        _uiStale = true;
    }

    /// <summary>The creature changed, so its skin is made again.</summary>
    public void Touch()
    {
        _assembly.Touch();
        _changed = _uiStale = true;
        Trying = false;
    }

    /// <summary>Which part goes on next.</summary>
    public void PickKind(string part) => _kind = Math.Max(0, _kinds.IndexOf(part));

    private void StartAdding()
    {
        if (_placing != null) { StopPlacing(); return; }
        if (_kind >= _kinds.Count) { SetStatus("There are no body parts."); return; }
        Hold(new CreatureJoint { Part = _kinds[_kind], Blend = _rules.PartBlend, Mirror = true }, null);
    }

    private void StartPlacing()
    {
        if (_placing != null) { StopPlacing(); return; }
        if (_selected is not { } joint) { SetStatus("The body stays where it is. Pick a part."); return; }
        // Off it comes, so that the skin under it can be clicked.
        int from = Index;
        _assembly.Joints.Remove(joint);
        _assembly.Touch();
        Hold(joint, from);
    }

    private void Hold(CreatureJoint joint, int? from)
    {
        (_placing, _tookFrom) = (joint, from);
        SetStatus($"Click the body to put the {joint.Part.Id} on. Right-click to stop.");
    }

    private void StopPlacing()
    {
        if (_placing is { } joint && _tookFrom is { } from)
        {
            _assembly.Joints.Insert(Math.Min(from, _assembly.Joints.Count), joint);
            _assembly.Touch();
        }
        _placing = null;
        SetStatus(string.Empty);
    }

    /// <summary>Puts on what is being placed, straight out of the skin under a ray.</summary>
    public bool PlaceAt(Vector3D<double> from, Vector3 direction)
    {
        // Until the part in hand is off the skin, a click could put it on itself.
        if (_placing is not { } joint || !_assembly.Settled || !_assembly.FindSpot(Near(from), direction, joint, _rules.RootDepth, out var spot)) return false;
        // One in the middle has no other side, and parts are made for the left, which is +X.
        if (MathF.Abs(spot.Skin.X) < _assembly.ShapeOf(joint).Radius * joint.Scale) joint.Mirror = false;
        if (joint.Mirror && spot.Skin.X < 0f) spot = spot.Flipped();
        if (!_assembly.Place(joint, spot.Root, spot.Turn, spot.Bone)) return false;
        _assembly.Joints.Insert(Math.Min(_tookFrom ?? int.MaxValue, _assembly.Joints.Count), joint);
        _placing = null;
        Select(joint);
        Touch();
        SetStatus($"The {joint.Part.Id} is on the {joint.Bone}.");
        return true;
    }

    /// <summary>Hangs the part on another bone. It stays where it is.</summary>
    public void MoveToBone(string bone)
    {
        if (_selected is not { } joint || _placing != null) return;
        int on = _assembly.Last is { } last ? Array.IndexOf(last.Mesh.Skeleton!.BoneNames, bone) : -1;
        if (on < 0) return;
        if (_assembly.Last!.Owners[on] == joint) { SetStatus("A part can't hang from itself."); return; }
        if (!_assembly.TryPose(joint, out var at, out var turn) || !_assembly.Place(joint, at, turn, bone)) return;
        Touch();
        SetStatus($"The {joint.Part.Id} hangs from the {bone}.");
    }

    private void Remove()
    {
        if (_placing != null)
        {
            // It is in hand, so it only has to stay off.
            _changed |= _tookFrom != null;
            _placing = null;
            Select(_assembly.Joints.FirstOrDefault());
            SetStatus(string.Empty);
            return;
        }
        if (_selected is not { } joint) return;
        int at = Index;
        _assembly.Joints.Remove(joint);
        Select(_assembly.Joints.ElementAtOrDefault(Math.Clamp(at, 0, Math.Max(0, _assembly.Joints.Count - 1))));
        Touch();
        SetStatus($"Took the {joint.Part.Id} off.");
    }

    /// <summary>Saves the parts in the creature, or in a new one that is like it in everything else.</summary>
    public bool Save(string id)
    {
        string loaded = _view.PreviewPrototype;
        if (_placing != null) { SetStatus("Put the part on first, or right-click to stop."); return false; }
        if (!Settled) { SetStatus("The skin is still being joined."); return false; }
        if (_assembly.Last!.Problems.Count > 0) { SetStatus("Not saved: a part isn't joined (red)."); return false; }
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return false; }
        bool same = string.Equals(id, loaded, StringComparison.OrdinalIgnoreCase);
        if (!same && (Proto.HasEntityPrototype(id) || Proto.TryIndex<CreaturePrototype>(id) != null)) { SetStatus($"There already is a {id}. Load it to change it."); return false; }
        try
        {
            var saved = CreatureAuthoring.Clone(_assembly.Creature, same ? _assembly.Creature.ID : id);
            string entity = same ? string.Empty : CreatureAuthoring.EntityText(id, loaded, CreatureMesh.Prefix + id);
            string path = same ? CreatureAuthoring.Save(saved) : CreatureAuthoring.SaveNew(saved, entity);
            Proto.RegisterDataPrototype(saved);
            _meshes.Forget(CreatureMesh.Prefix + saved.ID);
            _meshes.Forget(CreatureMesh.Prefix + saved.ID + CreatureFurMesh.KeySuffix);
            if (!same)
            {
                Proto.RegisterEntityText(entity);
                ListCreatures();
                LoadCreature(id);
            }
            _changed = false;
            Edits.Saved();
            SetStatus($"Saved {(same ? loaded : id)} in {Path.GetFileName(path)}. The next one that appears has these parts.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving creature '{id}' failed: {ex.Message}");
            SetStatus($"Not saved: {ex.Message}");
            return false;
        }
    }

    // =====================================================================================================
    // The view
    // =====================================================================================================

    private Vector3D<double> Eye => _view.Camera.IsAlive() ? _view.Camera.Get<TransformComponent>().Position : _view.Focus;

    private Vector3 Near(Vector3D<double> world) => (world - _view.Origin).ToFloat();
    private Vector3D<double> World(Vector3 near) => _view.Origin + near.ToDouble();

    private void UseMouse()
    {
        bool overUi = Input.IsMouseCapturedByUi;
        if (_placing != null)
        {
            if (Input.IsMouseButtonPressed(MouseButton.Right)) StopPlacing();
            else if (!overUi && Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var at, out var way) && !PlaceAt(at, way)) SetStatus("There is no body there.");
            return;
        }

        if (_selected is { } joint && _assembly.TryPose(joint, out var near, out var turn))
        {
            var (place, size) = (World(near), new Vector3(joint.Scale));
            if (Gizmo.Update(ref place, ref turn, ref size, Eye, !overUi)) Transform(place, turn, size.X);
            if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
        }
        ListClay();
        _view.Basis(out var forward, out _, out _);
        if (_handles.Update(_clay, forward, !overUi, out int ball, out var to, out float notches))
            ShapeBall(ball, to, _assembly.Clay(_selected)[ball].Radius * MathF.Max(0.1f, 1f + notches * _rules.ClayStep));
        if (_handles.HasMouse) return;
        if (!overUi && Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var from, out var direction))
        {
            if (FurBrushMode != 0) StampFurBrushAt(from, direction, FurBrushMode == 1 ? 1.35f : 0f);
            else PickAt(from, direction);
        }
    }

    /// <summary>Where the balls of what is picked are now.</summary>
    private void ListClay()
    {
        _clay.Clear();
        var (at, turn, size) = (Vector3.Zero, Quaternion.Identity, 1f);
        if (_selected is { } joint)
        {
            if (!_assembly.TryPose(joint, out at, out turn)) return;
            size = joint.Scale;
        }
        foreach (var ball in _assembly.Clay(_selected)) _clay.Add(World(at + Vector3.Transform(ball.At * size, turn)));
    }

    /// <summary>Puts a ball of the picked clay somewhere and sets how thick it is, as its handle does. The root of a part stays: the gizmo moves it.</summary>
    public void ShapeBall(int ball, Vector3D<double> to, float radius)
    {
        var clay = _assembly.Clay(_selected);
        if (ball < 0 || ball >= clay.Count) return;
        var near = Near(to);
        if (_selected is { } joint)
        {
            if (!_assembly.TryPose(joint, out var at, out var turn)) return;
            near = ball == 0 ? clay[0].At : Vector3.Transform(near - at, Quaternion.Inverse(turn)) / joint.Scale;
        }
        // Both sides of a body match, so its middle stays in the middle.
        else near.X = clay[ball].At.X;
        _assembly.Shape(_selected, ball, near, radius, _rules.LeastClay, _rules.MostClay);
        _changed = _uiStale = true;
    }

    /// <summary>Stamps a bone-local zero-texture fur brush stroke on the creature surface under a ray (Grow or Trim).</summary>
    public bool StampFurBrushAt(Vector3D<double> from, Vector3 direction, float lengthScale, float radius = 0.085f)
    {
        if (_assembly.Last is not { } last || !last.Hit(Near(from), direction, out Vector3 at, out _, out int bone)) return false;
        var skel = last.Mesh.Skeleton;
        if (skel == null || bone < 0 || bone >= skel.BoneNames.Length) return false;
        string boneName = skel.BoneNames[bone];
        if (!skel.BoneInfo.TryGetValue(boneName, out var info)) return false;
        Vector3 localPos = Vector3.Transform(at, info.InvBindPose);

        // If painting fur on a bald creature, seed a plush default coat (length 0 on body so only brushed patches grow!)
        if (_assembly.Creature.Fur == null && lengthScale > 0.05f)
            _assembly.Creature.Fur = new CreatureFur { Length = 0.028f, Density = 125f, Clumpiness = 0.68f, Droop = 0.45f, Thickness = 0.82f, Shells = 14 };

        _assembly.Creature.FurBrushes.Add(new FurBrushStroke
        {
            Bone = boneName,
            LocalPos = localPos,
            Radius = Math.Clamp(radius, 0.02f, 0.40f),
            LengthScale = Math.Clamp(lengthScale, 0f, 2.0f),
        });
        Touch();
        return true;
    }

    /// <summary>Picks the part under a ray, on whichever side it is, or the body.</summary>
    public bool PickAt(Vector3D<double> from, Vector3 direction)
    {
        if (_assembly.Last is not { } last || !last.Hit(Near(from), direction, out _, out _, out int bone) || (last.Owners[bone] is { } owner && !_assembly.Joints.Contains(owner))) return false;
        Select(last.Owners[bone]);
        return true;
    }

    /// <summary>Moves, turns and sizes the picked part, as the gizmo does.</summary>
    public void Transform(Vector3D<double> place, Quaternion turn, float size)
    {
        if (_selected is not { } joint || !_assembly.Place(joint, Near(place), turn)) return;
        joint.Scale = MathF.Max(size, _rules.LeastPartSize);
        Touch();
    }

    private void Draw()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        if (Trying) { _view.EndDots(); return; }
        foreach (var joint in _assembly.Joints)
        {
            if (!_assembly.TryPose(joint, out var at, out var turn)) continue;
            bool problem = _assembly.Last!.Problems.ContainsKey(joint);
            if (problem || joint == _selected) Outline(joint, at, turn, problem ? ProblemColor : SelectedColor, true);
            else Outline(joint, at, turn, PartColor, false);
        }
        if (_placing is { } held)
        {
            if (!Input.IsMouseCapturedByUi && EditorViewport.TryMouseRay(out var from, out var way) && _assembly.FindSpot(Near(from), way, held, _rules.RootDepth, out var spot))
                Outline(held, spot.Root, spot.Turn, GhostColor, true);
        }
        else
        {
            ListClay();
            _handles.Draw(_view.Pen, _clay, SelectedColor);
            if (_selected is { } joint && _assembly.TryPose(joint, out var at, out var turn)) Gizmo.Draw(_view.Pen, World(at), turn, Eye);
        }
        _view.EndDots();
    }

    /// <summary>It breathes and looks around, but not while something on it is in hand.</summary>
    private void Animate()
    {
        var preview = _view.Preview;
        if (!SkeletonHierarchy.IsAlive(preview) || _assembly.Last is not { } last) return;
        if (!preview.Has<CreatureRigComponent>()) AddComponent(preview, new CreatureRigComponent());
        ref var rig = ref preview.Get<CreatureRigComponent>();
        if (_shown) rig.Spine = last.Spine;
        rig.Still = Gizmo.Dragging || _handles.HasMouse || _placing != null || !Settled;
    }

    /// <summary>The ring at the root of a part, and its bones.</summary>
    private void Outline(CreatureJoint joint, Vector3 at, Quaternion turn, Vector4 color, bool strong)
    {
        const int around = 28;
        var shape = _assembly.ShapeOf(joint);
        Vector3D<double> Put(Vector3 p) => World(at + Vector3.Transform(p * joint.Scale, turn));
        var ring = new Vector3D<double>[around];
        for (int i = 0; i < around; i++)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / around);
            ring[i] = Put(new Vector3(cos, 0f, sin) * shape.Radius);
        }
        _view.Pen.Polyline(ring, color, strong ? 3f : 1.8f, closed: true);
        if (shape.Bones.Length > 1) _view.Pen.Polyline(shape.Bones.Select(Put).ToArray(), color, strong ? 3f : 1.8f, closed: false);
    }

    // =====================================================================================================
    // The panel
    // =====================================================================================================

    private string Describe(CreatureJoint joint) =>
        $"{joint.Part.Id}{(joint.Mirror ? " x2" : "")}  ({joint.Bone})" + (_assembly.Last?.Problems.ContainsKey(joint) == true ? "  !" : "");

    private void RefreshUi()
    {
        _uiStale = false;
        var joint = _placing ?? _selected;
        SetText("StatusLabel", _status);
        SetText("CreatureLabel", _view.PreviewPrototype + (_changed ? " *" : ""));
        SetText("JointLabel", (joint == null ? "The body" : Describe(joint)));
        SetText("KindLabel", (_kind < _kinds.Count ? _kinds[_kind] : "-"));
        SetText("BoneLabel", (joint?.Bone ?? "-"));
        SetText("PlaceButton", _placing != null ? "Stop" : "Move with mouse");
        SetText("SpaceButton", Gizmo.Local ? "Axes: part" : "Axes: world");
        SetText("MirrorButton", joint?.Mirror == true ? "Mirror: on" : "Mirror: off");
        SetText("SelectedLabel", joint == null ? "Drag a dot to shape the clay, scroll over it to make it thicker."
            : _assembly.Last?.Problems.TryGetValue(joint, out string? problem) == true ? $"Not joined: {problem}" : $"{joint.Scale * 100f:0}%, blended over {joint.Blend * 100f:0.#} cm");
    }

    public void SetStatus(string text)
    {
        _status = text;
        _uiStale = true;
        if (text.Length > 0) LogInfo(text);
    }

    private string GetText(string name) =>
        _widgets.TryGetValue(name, out var widget) && widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private void SetText(string name, string text)
    {
        if (_widgets.TryGetValue(name, out var widget)) SetText(widget, text);
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }
}
