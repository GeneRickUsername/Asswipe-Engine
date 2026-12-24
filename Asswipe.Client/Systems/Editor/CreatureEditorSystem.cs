using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "CreatureEditor" screen (Editor Selector > Creature Editor): puts organs into a creature with the mouse, and
/// moves, turns and sizes them with the <see cref="TransformGizmo"/>. An organ's outline is the very shape that hits are
/// tested against (<see cref="OrganShape"/>), so a bigger one is easier to hit. What clips the skin or another organ is red.
///
/// <para>Save writes the organs into the creature's prototype, or makes a new creature under another name.</para>
/// Runs at Main / -60 like the other editors.
/// </summary>
public sealed class CreatureEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private BodySystem _body = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;

    public const string ScreenId = "CreatureEditor";
    public const string DefaultPrototype = "HumanBody";
    private static readonly Vector3D<double> StagePlace = new(0.0, 5600.0, 0.0);

    private static readonly Vector4 OrganColor = new(0.35f, 0.85f, 1f, 0.85f);
    private static readonly Vector4 SelectedColor = new(1f, 0.78f, 0.25f, 1f);
    private static readonly Vector4 ClipColor = new(1f, 0.3f, 0.25f, 0.95f);
    private static readonly Vector4 AimedColor = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 GhostColor = new(0.4f, 1f, 0.5f, 0.9f);
    private const float LookFar = 1000f;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private EditorDropdowns _drops = null!;
    private EditorDropdown _creatureDrop = null!, _organDrop = null!, _kindDrop = null!, _boneDrop = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private readonly Dictionary<string, Entity> _widgets = new();
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private readonly List<string> _creatures = new();
    private readonly List<string> _boneNames = new();
    private readonly CreatureOrgans _organs = new();
    private readonly CreatureSkin _skin = new();
    private readonly List<CreatureProperty> _properties = new();
    private CreatureEditorRulesPrototype _rules = new();
    private BodyComponent _bodyPlan = new();
    private RagdollProfilePrototype? _colliders;
    private int _selected = -1, _property, _kind;
    private bool _ready, _changed, _clipsStale, _uiStale = true, _coarse;
    private List<int> _aimed = new();
    private string _status = string.Empty;

    /// <summary>What the next click in the view puts in the body. Null: a click picks an organ.</summary>
    private OrganDefinition? _placing;
    private bool _placingIsNew;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, MinScale = OrganShape.Least };
    /// <summary>Left and right organs change together.</summary>
    public bool Mirror { get; private set; } = true;
    public CreatureOrgans Organs => _organs;
    public OrganDefinition? Selected => _selected >= 0 && _selected < _organs.All.Count ? _organs.All[_selected] : null;
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public EditorViewport View => _view;
    public bool Ready => _ready;
    public bool SkinReady => _skin.Ready;
    public bool Placing => _placing != null;
    public bool Changed => _changed;
    public string StatusText => _status;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, StagePlace, "EditorOverlayDot");
        _drops = new EditorDropdowns(Proto, "CreatureEditorDropRow", SetText);
        _creatureDrop = _drops.Add("creature", "CreatureDropdown", () => _creatures, () => _creatures.IndexOf(_view.PreviewPrototype), i => LoadCreature(_creatures[i]));
        _organDrop = _drops.Add("organ", "OrganDropdown", () => _organs.All.Select(Describe).ToList(), () => _selected, Select);
        _kindDrop = _drops.Add("kind", "KindDropdown", () => _rules.Organs.Select(o => o.Id).ToList(), () => _kind, PickKind);
        _boneDrop = _drops.Add("bone", "BoneDropdown", () => _boneNames, () => _boneNames.IndexOf(Selected?.Bone ?? string.Empty), i => MoveToBone(_boneNames[i]));
    }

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

        if (!_ready && SkeletonHierarchy.IsAlive(_view.Preview)) StandUp();
        _view.UpdateCamera(blockMouse: Gizmo.Dragging || OverList());
        if (_ready)
        {
            // The skin is only there once the mesh is loaded.
            if (!_skin.Ready && _skin.Take(_view.Preview, _meshes)) _clipsStale = _uiStale = true;
            UseMouse();
            if (_clipsStale)
            {
                _organs.FindClips(_skin, _rules.ClipAllowed);
                _clipsStale = false;
                _uiStale = true;
            }
        }
        Draw();
        _drops.Sync();
        if (_uiStale) RefreshUi();
    }

    private bool OverList() => _drops.All.Any(d => d.Open && d.List.IsAlive() && d.List.Has<WidgetRectComponent>() && d.List.Get<WidgetRectComponent>().Contains(Input.MousePosition));

    // =====================================================================================================
    // Opening and closing
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _widgets.Clear();
        foreach (string name in new[] { "StatusLabel", "CreatureLabel", "OrganLabel", "KindLabel", "BoneLabel", "PlaceButton", "SpaceButton", "MirrorButton", "PropertyLabel", "StepButton",
                     "ValueInput", "NameInput", "SelectedLabel", "AimLabel", "CreatureInput" })
            _widgets[name] = Proto.FindWidget(root, name);
        _drops.Attach(root);

        _rules = Proto.TryIndex<CreatureEditorRulesPrototype>(CreatureEditorRulesPrototype.DefaultId) ?? new CreatureEditorRulesPrototype();
        (Gizmo.MoveSnap, Gizmo.RotateSnapDegrees, Gizmo.ScaleSnap) = (_rules.MoveSnap, _rules.TurnSnap, _rules.SizeSnap);
        ListCreatures();
        _view.PlaceStage(StagePlace);
        _view.EnsureCamera();

        string first = _creatures.Contains(OpensWith) ? OpensWith : _creatures.Contains(DefaultPrototype) ? DefaultPrototype : _creatures.FirstOrDefault() ?? string.Empty;
        if (first.Length > 0) LoadCreature(first);
        else SetStatus("There is no creature with a body.");
    }

    private void Detach()
    {
        _view.Close();
        _drops.Detach();
        _organs.Clear();
        _widgets.Clear();
        _root = _overlay = Entity.Null;
        _placing = null;
        _aimed.Clear();
        _ready = _changed = false;
        _selected = -1;
    }

    private void ListCreatures()
    {
        _creatures.Clear();
        _creatures.AddRange(_view.MeshPrototypeIds().Where(id =>
            Proto.TryGetEntityPrototype(id)!.Components.Keys.Any(k => string.Equals(k, OrganAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>The creature to start with the next time the screen opens.</summary>
    public string OpensWith { get; set; } = DefaultPrototype;

    /// <summary>Puts a creature on the stage with the organs its prototype has. What wasn't saved is gone.</summary>
    public void LoadCreature(string id)
    {
        _organs.Clear();
        _boneNames.Clear();
        _placing = null;
        (_ready, _changed, _selected, _uiStale) = (false, false, -1, true);
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }

        TakeOrgans();
        _colliders = _view.PrototypeRagdollProfile(id) is { } profile ? Proto.TryIndex<RagdollProfilePrototype>(profile) : null;
        _skin.Take(Entity.Null, _meshes);
        OpensWith = id;
        SetText("CreatureInput", id);
        SetStatus($"Loading {id}.");
    }

    private void TakeOrgans()
    {
        _bodyPlan = _view.Preview.Has<BodyComponent>() ? _view.Preview.Get<BodyComponent>() : new BodyComponent();
        foreach (var organ in _bodyPlan.Organs ?? new List<OrganDefinition>())
        {
            var mine = OrganAuthoring.Clone(organ);
            if (mine.Id.Length == 0) mine.Id = mine.Kind.ToString();
            _organs.All.Add(mine);
        }
    }

    private void StandUp()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null || !_organs.Stand(_view.Preview)) return;
        _ready = _clipsStale = true;
        // A creature that is made of parts gets its hit shapes from them, and its organs unless it has its own.
        if (_view.Preview.Has<RagdollComponent>()) _colliders ??= Proto.TryIndex<RagdollProfilePrototype>(_view.Preview.Get<RagdollComponent>().Profile.Id ?? string.Empty);
        if (_organs.All.Count == 0) TakeOrgans();
        _boneNames.AddRange(_organs.Bones.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Select(_organs.All.Count > 0 ? 0 : -1);
        SetStatus($"{_view.PreviewPrototype} has {_organs.All.Count} organs.");
    }

    // =====================================================================================================
    // Buttons
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("cre:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("cre:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiStale = true;
        switch (action)
        {
            case "cre:creature-dropdown": _drops.Toggle(_creatureDrop); break;
            case "cre:organ-dropdown": _drops.Toggle(_organDrop); break;
            case "cre:kind-dropdown": _drops.Toggle(_kindDrop); break;
            case "cre:bone-dropdown": _drops.Toggle(_boneDrop); break;
            case "cre:drop-pick": _drops.PickFromRow(widget); break;
            case "cre:creature-prev" or "cre:creature-next" when _creatures.Count > 0:
                LoadCreature(_creatures[Step(_creatures.IndexOf(_view.PreviewPrototype), action, _creatures.Count)]);
                break;
            case "cre:organ-prev" or "cre:organ-next" when _organs.All.Count > 0: Select(Step(_selected, action, _organs.All.Count)); break;
            case "cre:property-prev" or "cre:property-next" when _properties.Count > 0: _property = Step(_property, action, _properties.Count); break;
            case "cre:value-prev" or "cre:value-next" when Selected != null && _property < _properties.Count:
                var stepped = _properties[_property];
                SetProperty(stepped.Get() + (action.EndsWith("next") ? 1f : -1f) * stepped.Step * (_coarse ? 5f : 1f));
                break;
            case "cre:value": TypeValue(text); break;
            case "cre:step": _coarse = !_coarse; break;
            case "cre:space": Gizmo.Local = !Gizmo.Local; break;
            case "cre:mirror": Mirror = !Mirror; break;
            case "cre:add": StartAdding(); break;
            case "cre:place": StartPlacing(); break;
            case "cre:pair": MakePair(); break;
            case "cre:remove": Remove(); break;
            case "cre:rename": Rename((text.Length > 0 ? text : GetText("NameInput")).Trim()); break;
            case "cre:revert": LoadCreature(_view.PreviewPrototype); break;
            case "cre:save": Save((text.Length > 0 ? text : GetText("CreatureInput")).Trim()); break;
        }
    }

    private static int Step(int from, string action, int count) => ((Math.Max(from, 0) + (action.EndsWith("next") ? 1 : -1)) % count + count) % count;

    public void Select(int index)
    {
        _selected = index >= 0 && index < _organs.All.Count ? index : -1;
        _properties.Clear();
        if (Selected is { } organ) _properties.AddRange(OrganProperty.Of(organ, _rules));
        _property = Math.Clamp(_property, 0, Math.Max(0, _properties.Count - 1));
        _uiStale = true;
    }

    private void Touch(OrganDefinition organ)
    {
        if (Mirror) _organs.Follow(organ);
        _changed = _clipsStale = _uiStale = true;
    }

    /// <summary>Which kind of organ goes in next.</summary>
    public void PickKind(int index) => _kind = Math.Clamp(index, 0, Math.Max(0, _rules.Organs.Count - 1));

    /// <summary>The organ that is picked for adding goes along with the mouse until a click puts it in.</summary>
    private void StartAdding()
    {
        if (!_ready || _kind >= _rules.Organs.Count) { SetStatus("The creature isn't ready yet."); return; }
        if (_placingIsNew && _placing != null) { StopPlacing(); return; }
        _placing = OrganAuthoring.Clone(_rules.Organs[_kind]);
        _placingIsNew = true;
        SetStatus($"Click the body to put the {_placing.Id} in. Right-click to stop.");
    }

    private void StartPlacing()
    {
        if (_placing != null) { StopPlacing(); return; }
        if (Selected is not { } organ) { SetStatus("Pick an organ first."); return; }
        (_placing, _placingIsNew) = (organ, false);
        SetStatus($"Click the body to move the {organ.Id} there. Right-click to stop.");
    }

    private void StopPlacing()
    {
        _placing = null;
        SetStatus(string.Empty);
    }

    /// <summary>Puts in what is being placed, in the middle of the body under a ray, on the part that a shot along it would hit.</summary>
    public bool PlaceAt(Vector3D<double> from, Vector3 direction)
    {
        if (_placing is not { } organ || !FindSpot(from, direction, organ, out var pose, out string bone)) return false;
        if (_placingIsNew)
        {
            bool pair = Mirror && _rules.Pairs.Contains(organ.Kind) && !_organs.Taken(organ.Id + 'L') && !_organs.Taken(organ.Id + 'R');
            organ.Id = _organs.Free(organ.Id);
            _organs.All.Add(organ);
            _organs.Place(organ, pose, mirror: false, bone);
            if (pair) _organs.Pair(organ);
        }
        else _organs.Place(organ, pose, Mirror, bone);
        _placing = null;
        Select(_organs.All.IndexOf(organ));
        _changed = _clipsStale = true;
        SetStatus($"{organ.Id} is on the {organ.Bone}.");
        return true;
    }

    private bool FindSpot(Vector3D<double> from, Vector3 direction, OrganDefinition organ, out ColliderPose pose, out string bone)
    {
        (pose, bone) = (default, string.Empty);
        float nearest = LookFar;
        Vector3D<double> middle = default;
        foreach (var part in _colliders?.Bodies ?? new List<BoneColliderDefinition>())
        {
            if (!_organs.Bones.TryGetValue(part.Bone, out var e) || !SkeletonHierarchy.IsAlive(e)) continue;
            var there = BoneColliderMath.GetWorldPose(SkeletonHierarchy.ComputeWorldMatrix(e), part);
            if (!BoneColliderMath.Raycast(part, there, from, direction, nearest, out var hit)) continue;
            (nearest, bone) = (hit.Distance, part.Bone);
            middle = from + (direction * Vector3.Dot((there.Center - from).ToFloat(), direction)).ToDouble();
        }
        // A creature without hit shapes has its skin to go by.
        bool onPart = bone.Length > 0;
        if (!onPart) bone = _skin.BoneAt(from, direction) ?? organ.Bone;
        if (_skin.Middle(from, direction, out var inside)) middle = inside;
        else if (!onPart) return false;
        if (!_organs.Bones.TryGetValue(bone, out var on) || !SkeletonHierarchy.IsAlive(on)) return false;
        pose = new ColliderPose(middle, OrganShape.Concat(organ.Rotation, BoneColliderMath.ExtractRotation(SkeletonHierarchy.ComputeWorldMatrix(on))));
        return true;
    }

    /// <summary>Hangs the organ on another bone. It stays where it is.</summary>
    public void MoveToBone(string bone)
    {
        if (Selected is not { } organ) return;
        if (_organs.TryPose(organ, out var pose)) _organs.Place(organ, pose, Mirror, bone);
        else organ.Bone = bone;
        Touch(organ);
        SetStatus($"{organ.Id} is on the {bone}.");
    }

    private void MakePair()
    {
        if (Selected is not { } organ) return;
        if (_organs.Pair(organ) is not { } other) { SetStatus($"{organ.Id} already has another side."); return; }
        Touch(organ);
        SetStatus($"Made {organ.Id} and {other.Id}.");
    }

    private void Remove()
    {
        if (Selected is not { } organ) return;
        if (_placing == organ) _placing = null;
        _organs.All.Remove(organ);
        Select(Math.Min(_selected, _organs.All.Count - 1));
        _changed = _clipsStale = true;
        SetStatus($"Took {organ.Id} out.");
    }

    private void Rename(string name)
    {
        if (Selected is not { } organ || name == organ.Id) return;
        if (!PrototypeFileWriter.IsValidId(name)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return; }
        if (!string.Equals(name, organ.Id, StringComparison.OrdinalIgnoreCase) && _organs.Taken(name)) { SetStatus($"There already is a {name}."); return; }
        organ.Id = name;
        _changed = _clipsStale = true;
        SetStatus($"Renamed it to {name}.");
    }

    private void TypeValue(string text)
    {
        if (!float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value)) SetStatus($"'{text}' is no number.");
        else SetProperty(value);
    }

    private void SetProperty(float value)
    {
        if (Selected is not { } organ || _property >= _properties.Count) return;
        _properties[_property].Set(value);
        Touch(organ);
    }

    /// <summary>Saves the organs in the creature, or in a new one that is like it in everything else.</summary>
    public bool Save(string id)
    {
        string loaded = _view.PreviewPrototype;
        if (!_ready) { SetStatus("The creature isn't ready yet."); return false; }
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return false; }
        bool same = string.Equals(id, loaded, StringComparison.OrdinalIgnoreCase);
        if (same) id = loaded;
        else if (Proto.HasEntityPrototype(id)) { SetStatus($"There already is a {id}. Load it to change it."); return false; }
        try
        {
            string path = OrganAuthoring.Save(id, loaded, _bodyPlan, _organs.All, out string text);
            if (same) Proto.ReloadEntityComponent(id, OrganAuthoring.ComponentName, text);
            else
            {
                Proto.RegisterEntityText(text);
                ListCreatures();
                LoadCreature(id);
            }
            _changed = false;
            SetStatus($"Saved {id} in {Path.GetFileName(path)}. The next one that appears has these organs.");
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

    private void UseMouse()
    {
        bool overUi = Input.IsMouseCapturedByUi || OverList();
        if (_placing != null)
        {
            if (Input.IsMouseButtonPressed(MouseButton.Right)) StopPlacing();
            else if (!overUi && Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var at, out var way) && !PlaceAt(at, way)) SetStatus("There is no body there.");
            return;
        }

        if (Selected is { } organ && _organs.TryPose(organ, out var pose))
        {
            var (place, turn, size) = (pose.Center, pose.Rotation, organ.HalfExtents);
            if (Gizmo.Update(ref place, ref turn, ref size, Eye, !overUi)) Transform(new ColliderPose(place, turn), size);
            if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) { Aim(new List<int>()); return; }
        }

        if (overUi || !EditorViewport.TryMouseRay(out var from, out var direction)) { Aim(new List<int>()); return; }
        var under = ShotThrough(from, direction);
        if (Input.IsMouseButtonPressed(MouseButton.Left))
        {
            // Another click goes on to the one behind.
            var pick = under.Count > 0 ? under : _organs.OnPath(from, direction, LookFar);
            if (pick.Count > 0) Select(pick[(pick.IndexOf(_selected) + 1) % pick.Count]);
        }
        Aim(under);
    }

    /// <summary>Moves, turns and sizes the picked organ, as the gizmo does.</summary>
    public void Transform(in ColliderPose pose, Vector3 halfExtents)
    {
        if (Selected is not { } organ) return;
        organ.HalfExtents = Vector3.Max(halfExtents, new Vector3(OrganShape.Least));
        _organs.Place(organ, pose, mirror: false);
        Touch(organ);
    }

    /// <summary>The organs that a shot would go through, which gets as deep into the body as in the game.</summary>
    public List<int> ShotThrough(Vector3D<double> from, Vector3 direction)
    {
        var skin = _skin.Crossings(from, direction);
        return skin.Count == 0 ? new List<int>() : _organs.OnPath(from + (direction * skin[0]).ToDouble(), direction, _body.PenetrationDepth);
    }

    private void Aim(List<int> under)
    {
        if (_aimed.SequenceEqual(under)) return;
        _aimed = under;
        SetText("AimLabel", under.Count == 0 ? string.Empty : "A shot here goes through: " + string.Join(", ", under.Select(i => _organs.All[i].Id)));
    }

    private void Draw()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        if (_ready)
        {
            for (int i = 0; i < _organs.All.Count; i++)
            {
                if (!_organs.TryPose(_organs.All[i], out var pose)) continue;
                bool clips = i < _organs.Clips.Count && _organs.Clips[i].Any;
                Outline(pose, _organs.All[i].HalfExtents, _aimed.Contains(i) ? AimedColor : clips ? ClipColor : i == _selected ? SelectedColor : OrganColor, i == _selected);
            }
            if (_placing != null)
            {
                if (!Input.IsMouseCapturedByUi && EditorViewport.TryMouseRay(out var from, out var way) && FindSpot(from, way, _placing, out var spot, out _)) Outline(spot, _placing.HalfExtents, GhostColor, true);
            }
            else if (Selected is { } organ && _organs.TryPose(organ, out var pose)) Gizmo.Draw(_view.Pen, pose.Center, pose.Rotation, Eye);
        }
        _view.EndDots();
    }

    private void Outline(in ColliderPose pose, Vector3 half, Vector4 color, bool strong)
    {
        const int around = 28;
        Span<Vector3D<double>> ring = stackalloc Vector3D<double>[around];
        for (int axis = 0; axis < 3; axis++)
        {
            for (int i = 0; i < around; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * i / around);
                var on = axis == 0 ? new Vector3(0f, cos, sin) : axis == 1 ? new Vector3(cos, 0f, sin) : new Vector3(cos, sin, 0f);
                ring[i] = pose.Center + Vector3.Transform(on * half, pose.Rotation).ToDouble();
            }
            _view.Pen.Polyline(ring, color, strong ? 3f : 1.8f, closed: true);
        }
    }

    // =====================================================================================================
    // The panel
    // =====================================================================================================

    private string Describe(OrganDefinition organ)
    {
        int i = _organs.All.IndexOf(organ);
        return $"{organ.Id}  ({organ.Bone})" + (i < _organs.Clips.Count && _organs.Clips[i].Any ? "  !" : "");
    }

    private void RefreshUi()
    {
        _uiStale = false;
        var organ = Selected;
        SetText("StatusLabel", _status);
        SetText("CreatureLabel", _view.PreviewPrototype + (_changed ? " *" : "") + EditorDropdowns.Arrow(_creatureDrop));
        SetText("OrganLabel", (organ == null ? "(no organ)" : Describe(organ)) + EditorDropdowns.Arrow(_organDrop));
        SetText("KindLabel", (_kind < _rules.Organs.Count ? _rules.Organs[_kind].Id : "-") + EditorDropdowns.Arrow(_kindDrop));
        SetText("BoneLabel", (organ?.Bone ?? "-") + EditorDropdowns.Arrow(_boneDrop));
        SetText("PlaceButton", _placing != null && !_placingIsNew ? "Stop" : "Move with mouse");
        SetText("SpaceButton", Gizmo.Local ? "Axes: organ" : "Axes: world");
        SetText("MirrorButton", Mirror ? "Mirror: on" : "Mirror: off");
        SetText("StepButton", _coarse ? "coarse" : "fine");
        bool any = _property < _properties.Count;
        SetText("PropertyLabel", any ? _properties[_property].Name : "-");
        SetText("ValueInput", any ? _properties[_property].Get().ToString("0.####", CultureInfo.InvariantCulture) : string.Empty);
        SetText("NameInput", organ?.Id ?? string.Empty);
        SetText("SelectedLabel", organ == null ? string.Empty
            : $"{organ.HalfExtents.X * 200f:0.0} x {organ.HalfExtents.Y * 200f:0.0} x {organ.HalfExtents.Z * 200f:0.0} cm\n" + (_selected < _organs.Clips.Count ? _organs.Clips[_selected].ToString() : string.Empty));
    }

    private void SetStatus(string text)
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
