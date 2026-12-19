using Asswipe.Client.Systems.UI;
using Prop = Asswipe.Client.Systems.UI.PropertyTable.Row;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "WeaponEditor" screen (Editor Selector > Weapon Editor): edits a <see cref="WeaponDefinitionPrototype"/>
/// (one per combat weapon) on a preview skeleton.
///
/// <list type="bullet">
/// <item><b>Preview</b>: the skeleton holds the weapon at low ready (or at the sights) with its hands on the weapon's
/// sockets through IK: the firing hand on <c>Grip</c>, the off hand wherever the playing action puts it.</item>
/// <item><b>Sockets and parts</b>: add, select (list or click in the viewport), rename, and move/rotate the selected one
/// with the <see cref="TransformGizmo"/> (or nudge them as properties). Sockets serve as the weapon's override
/// locations: muzzle, grip, support hand, magazine well, ejection port, sight, throw release, action handle,
/// attachments.</item>
/// <item><b>Function</b>: kind (firearm, bow, blade, blunt, shield, unarmed, throwable) and its settings
/// (Receiver-style action/feed/trigger, capacity, chambering, cycle time, recoil; bow draw; throw speed; reach).</item>
/// <item><b>Action loop</b>: pick an action (fire, drop / seat magazine, rack, check ammo, reload, or a custom one),
/// play / loop / step it key by key, and tune its keys (time, slide, hammer, cant, magazine drop, draw, off-hand target,
/// event). Events run the weapon's real mechanics (<see cref="WeaponActionSimulator"/>: a firearm through
/// FirearmMechanics), so the state panel shows what a reload or a press check actually does.</item>
/// </list>
///
/// Save writes <c>Assets/Prototypes/Weapons/&lt;id&gt;.yml</c> and registers it: FirearmSystem and FirearmViewSystem use
/// it in game (step lengths, recoil, capacity, parts, sockets, the off hand's path during each step).
/// </summary>
public sealed class WeaponEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "WeaponEditor";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5400.0, 0.0);

    public enum Tab { Function, Melee, Ranged, Socket, Part, Action, Key }


    private static readonly Vector4 SocketColor = new(0.95f, 0.85f, 0.3f, 1f);
    private static readonly Vector4 SupportColor = new(0.4f, 0.9f, 1f, 1f);
    private static readonly Vector4 OutlineColor = new(1f, 0.6f, 0.2f, 1f);
    private static readonly string[] KnownEvents =
        { "", "TriggerPull", "EjectMagazine", "InsertMagazine", "RackSlide", "SlideStop", "ToggleSafety", "PressCheck", "CockHammer", "Nock", "Loose", "Release", "Strike", "Guard" };

    private EditorViewport _view = null!;
    public TransformGizmo Gizmo { get; } = new();
    public WeaponActionSimulator Sim { get; } = new();

    private PropertyTable? _table;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _weaponLabel, _skeletonLabel, _holdButton, _handsButton, _socketLabel, _partLabel, _spaceButton, _snapButton,
        _propTable, _stepButton, _nameInput, _actionLabel, _playButton, _loopButton, _timeLabel, _keyLabel, _stateLabel, _idInput, _modelLabel;
    private readonly Dictionary<Tab, Entity> _tabButtons = new();

    private readonly List<string> _weaponIds = new();
    private int _weaponIndex;
    private readonly List<string> _skeletons = new();

    /// <summary>The "no model" entry of the model list: the weapon is drawn from its box parts.</summary>
    public const string NoModel = "(none: boxes)";
    private readonly List<string> _modelFiles = new() { NoModel };
    private EditorDropdowns _drops = null!;
    private EditorDropdown _weaponDrop = null!, _skelDrop = null!, _modelDrop = null!;
    private Entity _modelEntity = Entity.Null;
    private string _modelLoaded = string.Empty;
    private WeaponDefinitionPrototype _def = new();
    private bool _dirty;
    private int _shape = -1;
    private bool _rigReady;
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private readonly List<(Entity Entity, Vector4 Color)> _partEntities = new();

    private int _socket = -1, _part = -1, _action = -1, _key = -1;
    private Tab _tab = Tab.Function;
    private readonly List<Prop> _props = new();
    private int _propIndex;
    private bool _coarse;
    private bool _sights;
    private bool _hands = true;
    private int _snap; // 0 off, 1 fine (5 mm / 5 deg), 2 coarse (1 cm / 15 deg)

    private float _time;
    private bool _playing;
    private float _speed = 1f;
    private Vector3 _seatGrip;

    private string _statusText = string.Empty;
    private bool _uiDirty = true;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    public WeaponDefinitionPrototype Working => _def;
    /// <summary>The entity drawing the weapon's saved model (Null while it draws box parts).</summary>
    public Entity ModelEntity => _modelEntity;
    /// <summary>The model file the model entity was spawned for (tests).</summary>
    public string ModelPath => _modelLoaded;
    /// <summary>Saved .obj files the model drop-down lists, "(none: boxes)" first (tests, debug).</summary>
    public IReadOnlyList<string> ModelFiles => _modelFiles;
    public IReadOnlyList<string> WeaponIds => _weaponIds;
    public bool WeaponDropdownOpen => _weaponDrop?.Open ?? false;
    public bool SkeletonDropdownOpen => _skelDrop?.Open ?? false;
    public bool ModelDropdownOpen => _modelDrop?.Open ?? false;
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public bool RigReady => _rigReady;
    public float Time => _time;
    public bool Playing => _playing;
    public Tab CurrentTab => _tab;
    public int SelectedSocket => _socket;
    public int SelectedPart => _part;
    public WeaponActionDefinition? CurrentAction => _action >= 0 && _action < _def.Actions.Count ? _def.Actions[_action] : null;
    public WeaponActionKey? CurrentKey => CurrentAction is { } a && _key >= 0 && _key < a.Keys.Count ? a.Keys[_key] : null;
    public string StatusText => _statusText;
    public string PropName => _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Name : string.Empty;
    public Graphics.Overlay.OverlayPen OverlayPen => _view.Pen;
    public Vector3D<double> CameraPosition => SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<TransformComponent>().Position : PreviewOrigin;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, PreviewOrigin, "EditorOverlayDot");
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

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        if (SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();

        _view.UpdateCamera(blockMouse: Gizmo.Dragging || _drops.All.Any(d => d.Open && d.List.IsAlive() && d.List.Has<WidgetRectComponent>() && d.List.Get<WidgetRectComponent>().Contains(Input.MousePosition)));
        if (_playing) Advance(deltaTime * _speed);
        if (_rigReady)
        {
            UpdateGizmoAndPicking();
            PoseWeapon();
        }
        DrawOverlay();
        if (_uiDirty) RefreshUi();
        _drops.Sync();
        _table?.Sync(_propTable, _props, _propIndex, _interaction.FocusedWidget);
    }

    // =====================================================================================================
    // Attach / load
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        Entity W(string name) => Proto.FindWidget(root, name);
        _status = W("StatusLabel"); _weaponLabel = W("WeaponLabel"); _skeletonLabel = W("SkeletonLabel"); _holdButton = W("HoldButton");
        _handsButton = W("HandsButton"); _socketLabel = W("SocketLabel"); _partLabel = W("PartLabel"); _spaceButton = W("GizmoSpaceButton");
        _snapButton = W("SnapButton"); _propTable = W("PropTable"); (_table ??= new PropertyTable(Proto, "wpn", visibleRows: 16)).Detach(); _stepButton = W("StepButton");
        _nameInput = W("NameInput"); _actionLabel = W("ActionLabel"); _playButton = W("PlayButton"); _loopButton = W("LoopButton");
        _timeLabel = W("TimeLabel"); _keyLabel = W("KeyLabel"); _stateLabel = W("StateLabel"); _idInput = W("IdInput"); _modelLabel = W("ModelLabel");
        _tabButtons.Clear();
        foreach (Tab t in Enum.GetValues<Tab>()) _tabButtons[t] = W("Tab" + t);

        _weaponIds.Clear();
        _weaponIds.AddRange(Proto.EnumeratePrototypes<CombatWeaponPrototype>().Select(w => w.ID));
        foreach (var d in Proto.EnumeratePrototypes<WeaponDefinitionPrototype>()) if (!_weaponIds.Contains(d.ID)) _weaponIds.Add(d.ID);
        _weaponIds.Sort(StringComparer.OrdinalIgnoreCase);
        _skeletons.Clear();
        _skeletons.AddRange(_view.MeshPrototypeIds());
        RefreshModelFiles();
        if (_drops == null)
        {
            _drops = new EditorDropdowns(Proto, "WeaponEditorDropRow", SetText);
            _weaponDrop = _drops.Add("weapon", "WeaponDropdown", () => _weaponIds, () => _weaponIndex, i => LoadWeapon(_weaponIds[i]));
            _skelDrop = _drops.Add("skeleton", "SkeletonDropdown", () => _skeletons, () => _skeletons.IndexOf(_def.Preview), i => SetSkeleton(_skeletons[i]));
            _modelDrop = _drops.Add("model", "ModelDropdown", () => _modelFiles, ModelIndex, i => SetModel(_modelFiles[i]));
        }
        _drops.Attach(root);

        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();
        _view.Yaw = -0.95f;
        _view.Pitch = 0.22f;
        _view.Distance = 1.5f;
        _view.FocusOffset = new Vector3(-0.17f, 1.3f, 0.3f);

        string initial = _def.ID.Length > 0 && _weaponIds.Contains(_def.ID) ? _def.ID : _weaponIds.Contains("Pistol") ? "Pistol" : _weaponIds.FirstOrDefault() ?? "Pistol";
        LoadWeapon(initial);
        _uiDirty = true;
    }

    private void Detach()
    {
        foreach (var (e, _) in _partEntities) if (SkeletonHierarchy.IsAlive(e)) DespawnEntity(e);
        _partEntities.Clear();
        DespawnModel();
        _drops?.Detach();
        _view.Close();
        _root = _overlay = Entity.Null;
        _rigReady = false;
        _playing = false;
    }

    /// <summary>Loads (or starts from a template) the definition of a weapon and previews it on its skeleton.</summary>
    public void LoadWeapon(string id)
    {
        var saved = Proto.TryIndex<WeaponDefinitionPrototype>(id);
        var combat = Proto.TryIndex<CombatWeaponPrototype>(id);
        _def = saved != null ? WeaponActions.Clone(saved) : WeaponActions.Template(id, combat?.Kind ?? WeaponKind.Firearm);
        _weaponIndex = Math.Max(0, _weaponIds.IndexOf(id));
        _dirty = saved == null;
        _socket = _def.Sockets.Count > 0 ? 0 : -1;
        _part = _def.Parts.Count > 0 ? 0 : -1;
        _action = _def.Actions.Count > 0 ? 0 : -1;
        _key = CurrentAction?.Keys.Count > 0 ? 0 : -1;
        _time = 0f;
        _playing = false;
        Sim.Reset(_def);
        Reseat();
        RefreshModelFiles();
        SetText(_idInput, id);
        LoadSkeleton(_def.Preview);
        RebuildProps();
        SetStatus(saved != null ? $"'{id}': {_def.Sockets.Count} sockets, {_def.Parts.Count} parts, {_def.Actions.Count} actions."
            : $"'{id}' has no definition yet: started from the {_def.Function.Kind} template. Save to keep it.");
    }

    private void SetSkeleton(string proto)
    {
        LoadSkeleton(proto);
        _dirty = true;
    }

    // =====================================================================================================
    // Model: the weapon is drawn from its saved .obj (Assets/Models), as in game
    // =====================================================================================================

    /// <summary>Lists the saved .obj files under Assets/Models, as the paths a weapon definition's model field holds.</summary>
    private void RefreshModelFiles()
    {
        _modelFiles.Clear();
        _modelFiles.Add(NoModel);
        string dir = Path.GetFullPath(Path.Combine("Assets", "Models"));
        if (Directory.Exists(dir))
            _modelFiles.AddRange(Directory.EnumerateFiles(dir, "*.obj").Select(f => "Assets/Models/" + Path.GetFileName(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        if (_def.Model.Length > 0 && !_modelFiles.Contains(_def.Model)) _modelFiles.Add(_def.Model);
    }

    private int ModelIndex() => _def.Model.Length == 0 ? 0 : Math.Max(0, _modelFiles.IndexOf(_def.Model));

    /// <summary>Draws the weapon from <paramref name="file"/> (an Assets/Models .obj; "(none: boxes)" or empty for the box parts).</summary>
    public void SetModel(string file)
    {
        if (file == NoModel) file = string.Empty;
        _def.Model = file;
        _dirty = true;
        RebuildProps();
        SetStatus(file.Length == 0 ? "Drawing the box parts." : $"Model {file}: set its position, rotation and scale under Properties > Function.");
    }

    private void DespawnModel()
    {
        if (SkeletonHierarchy.IsAlive(_modelEntity)) DespawnEntity(_modelEntity);
        _modelEntity = Entity.Null;
        _modelLoaded = string.Empty;
    }

    /// <summary>Spawns the model's entity (MeshLoadSystem loads the file) and places it with the weapon; hides it when there is no model.</summary>
    private bool PoseModel(Vector3D<double> origin, Quaternion rot)
    {
        if (_def.Model.Length == 0) { DespawnModel(); return false; }
        if (_modelLoaded != _def.Model || !SkeletonHierarchy.IsAlive(_modelEntity))
        {
            DespawnModel();
            _modelEntity = SpawnEntity();
            AddComponent(_modelEntity, new TransformComponent { Scale = Vector3.Zero });
            AddComponent(_modelEntity, new LoadMeshComponent { MeshPath = _def.Model });
            _modelLoaded = _def.Model;
        }
        Quaternion modelRot = _def.ModelRotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(_def.ModelRotation) : Quaternion.Identity;
        ref var t = ref _modelEntity.Get<TransformComponent>();
        t.Position = origin + Vector3.Transform(_def.ModelPosition, rot).ToDouble();
        t.Rotation = Quaternion.Normalize(Quaternion.Concatenate(modelRot, rot));
        t.Scale = _def.ModelScale;
        t.WorldMatrix = t.LocalMatrix;
        return true;
    }

    private void LoadSkeleton(string proto)
    {
        if (!_view.LoadPreview(proto, out string error))
        {
            if (proto != "PlayerEntity" && _view.LoadPreview("PlayerEntity", out _)) proto = "PlayerEntity";
            else { SetStatus(error); return; }
        }
        _def.Preview = proto;
        _rigReady = false;
        _bones.Clear();
    }

    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null) return;
        SkeletonHierarchy.BuildBoneNameMap(_view.Preview, _bones);
        _rigReady = true;
        _uiDirty = true;
    }

    /// <summary>The weapon is placed so its grip socket sits in the hand; re-seated when the grip socket is not being dragged.</summary>
    private void Reseat() => _seatGrip = _def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("wpn:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("wpn:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    private static int Dir(string action) => action.EndsWith("next") || action.EndsWith("inc") ? 1 : -1;
    private static int Wrap(int i, int n) => n <= 0 ? -1 : ((i % n) + n) % n;

    /// <summary>The property table (tests).</summary>
    public PropertyTable? Table => _table;

    /// <summary>Runs an editor action by name (buttons, console and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_table != null && _table.TryHandle(action, widget, text, _props, out int row, out bool changed))
        {
            string name = _props[row].Name;
            _propIndex = row;
            if (changed)
            {
                _dirty = true;
                RebuildProps(); // the kind (or a key's time order) changes the property list
                _propIndex = Math.Max(0, _props.FindIndex(p => p.Name == name));
            }
            return;
        }
        if (action.StartsWith("wpn:tab:", StringComparison.Ordinal) && Enum.TryParse<Tab>(action["wpn:tab:".Length..], true, out var tab))
        {
            SelectTab(tab);
            return;
        }

        switch (action)
        {
            case "wpn:weapon-prev":
            case "wpn:weapon-next":
                if (_weaponIds.Count == 0) break;
                _weaponIndex = Wrap(_weaponIndex + Dir(action), _weaponIds.Count);
                LoadWeapon(_weaponIds[_weaponIndex]);
                break;
            case "wpn:revert": LoadWeapon(_def.ID); break;
            case "wpn:template":
            {
                var kind = _def.Function.Kind;
                string preview = _def.Preview;
                _def = WeaponActions.Template(_def.ID, kind);
                _def.Preview = preview;
                _socket = _def.Sockets.Count > 0 ? 0 : -1; _part = _def.Parts.Count > 0 ? 0 : -1; _action = 0; _key = 0;
                Sim.Reset(_def); Reseat(); _dirty = true; RebuildProps();
                SetStatus($"Rebuilt '{_def.ID}' from the {kind} template.");
                break;
            }

            case "wpn:skel-prev":
            case "wpn:skel-next":
                if (_skeletons.Count == 0) break;
                SetSkeleton(_skeletons[Wrap(_skeletons.IndexOf(_def.Preview) + Dir(action), _skeletons.Count)]);
                break;
            case "wpn:weapon-dropdown": _drops.Toggle(_weaponDrop); break;
            case "wpn:skel-dropdown": _drops.Toggle(_skelDrop); break;
            case "wpn:model-dropdown": _drops.Toggle(_modelDrop); break;
            case "wpn:drop-pick": _drops.PickFromRow(widget); break;
            case "wpn:model-prev":
            case "wpn:model-next":
                SetModel(_modelFiles[Wrap(ModelIndex() + Dir(action), _modelFiles.Count)]);
                break;
            case "wpn:hold": _sights = !_sights; break;
            case "wpn:hands": _hands = !_hands; break;

            case "wpn:sock-prev":
            case "wpn:sock-next":
                SelectSocket(Wrap((_socket < 0 ? 0 : _socket) + Dir(action), _def.Sockets.Count));
                break;
            case "wpn:sock-add":
            {
                var at = _socket >= 0 && _socket < _def.Sockets.Count ? _def.Sockets[_socket].Position + new Vector3(0, 0.03f, 0) : Vector3.Zero;
                _def.Sockets.Add(new WeaponSocketDefinition { Name = UniqueName("Socket", _def.Sockets.Select(s => s.Name)), Position = at });
                SelectSocket(_def.Sockets.Count - 1);
                _dirty = true;
                SetStatus("Added a socket: drag the gizmo to place it, set its kind under Properties > Socket.");
                break;
            }
            case "wpn:sock-remove":
                if (_socket < 0 || _socket >= _def.Sockets.Count) break;
                SetStatus($"Removed socket '{_def.Sockets[_socket].Name}'.");
                _def.Sockets.RemoveAt(_socket);
                SelectSocket(Math.Min(_socket, _def.Sockets.Count - 1));
                _dirty = true;
                break;

            case "wpn:part-prev":
            case "wpn:part-next":
                SelectPart(Wrap((_part < 0 ? 0 : _part) + Dir(action), _def.Parts.Count));
                break;
            case "wpn:part-add":
            {
                var src = _part >= 0 && _part < _def.Parts.Count ? _def.Parts[_part] : null;
                _def.Parts.Add(new WeaponPartDefinition
                {
                    Name = UniqueName("Part", _def.Parts.Select(p => p.Name)), Position = (src?.Position ?? Vector3.Zero) + new Vector3(0, 0.04f, 0),
                    Size = src?.Size ?? new Vector3(0.03f, 0.03f, 0.1f), Color = src?.Color ?? new Vector4(0.2f, 0.2f, 0.22f, 1f),
                });
                SelectPart(_def.Parts.Count - 1);
                _dirty = true;
                break;
            }
            case "wpn:part-remove":
                if (_part < 0 || _part >= _def.Parts.Count) break;
                _def.Parts.RemoveAt(_part);
                SelectPart(Math.Min(_part, _def.Parts.Count - 1));
                _dirty = true;
                break;

            case "wpn:gizmo-space": Gizmo.Local = !Gizmo.Local; break;
            case "wpn:snap":
                _snap = (_snap + 1) % 3;
                Gizmo.MoveSnap = _snap == 0 ? 0f : _snap == 1 ? 0.005f : 0.01f;
                Gizmo.RotateSnapDegrees = _snap == 0 ? 0f : _snap == 1 ? 5f : 15f;
                break;

            case "wpn:prop-prev":
            case "wpn:prop-next":
                if (_props.Count == 0) break;
                _propIndex = Wrap(_propIndex + Dir(action), _props.Count);
                break;
            case "wpn:val-dec":
            case "wpn:val-inc":
                if (_propIndex < 0 || _propIndex >= _props.Count) break;
                _props[_propIndex].Step(Dir(action));
                _dirty = true;
                if (_tab == Tab.Function) RebuildProps(); // the kind changes which settings apply
                break;
            case "wpn:step": _coarse = !_coarse; break;
            case "wpn:rename": Rename((text.Length > 0 ? text : GetText(_nameInput)).Trim()); break;

            case "wpn:action-prev":
            case "wpn:action-next":
                SelectAction(Wrap((_action < 0 ? 0 : _action) + Dir(action), _def.Actions.Count));
                break;
            case "wpn:action-add":
            {
                var a = new WeaponActionDefinition { Name = UniqueName("Custom", _def.Actions.Select(x => x.Name)), Duration = 0.5f };
                a.Keys.Add(new WeaponActionKey { Time = 0f });
                a.Keys.Add(new WeaponActionKey { Time = 0.5f });
                _def.Actions.Add(a);
                SelectAction(_def.Actions.Count - 1);
                SelectTab(Tab.Action);
                _dirty = true;
                SetStatus("Added a custom action: add keys at the playhead, then set their channels and events.");
                break;
            }
            case "wpn:action-remove":
                if (CurrentAction == null) break;
                _def.Actions.RemoveAt(_action);
                SelectAction(Math.Min(_action, _def.Actions.Count - 1));
                _dirty = true;
                break;

            case "wpn:play":
                if (CurrentAction is not { } pa) break;
                if (!_playing && _time >= pa.Duration - 1e-4f) _time = 0f;
                _playing = !_playing;
                if (_playing && _time <= 0f) FireEvents(pa, -1f, 0f);
                break;
            case "wpn:rewind": _time = 0f; _playing = false; break;
            case "wpn:loop": if (CurrentAction is { } la) { la.Loop = !la.Loop; _dirty = true; } break;
            case "wpn:key-next": StepToKey(+1); break;
            case "wpn:key-prev": StepToKey(-1); break;
            case "wpn:time-dec":
            case "wpn:time-inc":
                if (CurrentAction is not { } ta) break;
                {
                    float to = Math.Clamp(_time + (action.EndsWith("inc") ? 1 : -1) * (_coarse ? 0.05f : 0.01f), 0f, ta.Duration);
                    if (to > _time) FireEvents(ta, _time <= 0f ? -1f : _time, to);
                    _time = to;
                }
                break;
            case "wpn:speed": _speed = _speed >= 1f ? 0.5f : _speed >= 0.5f ? 0.25f : 1f; break;
            case "wpn:key-add":
            {
                if (CurrentAction is not { } ka) break;
                var s = WeaponActions.Sample(ka, _time);
                var k = new WeaponActionKey
                {
                    Time = MathF.Round(_time * 100f) / 100f, Slide = s.Slide, Hammer = s.Hammer, Cant = s.Cant, Magazine = s.Magazine, Draw = s.Draw,
                    Support = s.SupportBlend < 0.5f ? s.SupportFrom : s.SupportTo,
                };
                ka.Keys.Add(k);
                WeaponActions.Normalize(ka);
                _key = ka.Keys.IndexOf(k);
                SelectTab(Tab.Key);
                _dirty = true;
                SetStatus($"Added a key at {k.Time:0.00} s with the channels as they are there.");
                break;
            }
            case "wpn:key-remove":
                if (CurrentAction is not { } ra || CurrentKey == null || ra.Keys.Count <= 1) break;
                ra.Keys.RemoveAt(_key);
                _key = Math.Min(_key, ra.Keys.Count - 1);
                RebuildProps();
                _dirty = true;
                break;
            case "wpn:sim-reset":
                Sim.Reset(_def);
                SetStatus("Weapon state reset (full magazine, spares in the pouch).");
                break;

            case "wpn:save":
                Save((text.Length > 0 ? text : GetText(_idInput)).Trim());
                break;
        }
    }

    private static string UniqueName(string stem, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!set.Contains(stem + i)) return stem + i;
    }

    public void SelectTab(Tab tab)
    {
        _tab = tab;
        _propIndex = 0;
        RebuildProps();
        SetText(_nameInput, tab switch
        {
            Tab.Socket when _socket >= 0 && _socket < _def.Sockets.Count => _def.Sockets[_socket].Name,
            Tab.Part when _part >= 0 && _part < _def.Parts.Count => _def.Parts[_part].Name,
            Tab.Action or Tab.Key when CurrentAction != null => CurrentAction.Name,
            _ => string.Empty,
        });
        _uiDirty = true;
    }

    public void SelectSocket(int i)
    {
        _socket = i >= 0 && i < _def.Sockets.Count ? i : -1;
        if (_tab != Tab.Socket) SelectTab(Tab.Socket); else { RebuildProps(); SetText(_nameInput, _socket >= 0 ? _def.Sockets[_socket].Name : string.Empty); }
    }

    public void SelectPart(int i)
    {
        _part = i >= 0 && i < _def.Parts.Count ? i : -1;
        if (_tab != Tab.Part) SelectTab(Tab.Part); else { RebuildProps(); SetText(_nameInput, _part >= 0 ? _def.Parts[_part].Name : string.Empty); }
    }

    public void SelectAction(int i)
    {
        _action = i >= 0 && i < _def.Actions.Count ? i : -1;
        _key = CurrentAction?.Keys.Count > 0 ? 0 : -1;
        _time = 0f;
        _playing = false;
        if (_tab is Tab.Action or Tab.Key) RebuildProps();
        _uiDirty = true;
    }

    /// <summary>Selects an action by name (tests, console).</summary>
    public bool SelectAction(string name)
    {
        int i = _def.Actions.FindIndex(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        SelectAction(i);
        return true;
    }

    /// <summary>Selects a socket by name (tests, console).</summary>
    public bool SelectSocket(string name)
    {
        int i = _def.Sockets.FindIndex(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        SelectSocket(i);
        return true;
    }

    /// <summary>Selects a property of the current tab by name (tests).</summary>
    public bool SelectProp(string name)
    {
        int i = _props.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        _propIndex = i;
        _uiDirty = true;
        return true;
    }

    private void Rename(string name)
    {
        if (name.Length == 0) return;
        switch (_tab)
        {
            case Tab.Socket when _socket >= 0 && _socket < _def.Sockets.Count:
            {
                string old = _def.Sockets[_socket].Name;
                _def.Sockets[_socket].Name = name;
                // Keys that sent the off hand to the old name follow the rename.
                foreach (var a in _def.Actions) foreach (var k in a.Keys) if (string.Equals(k.Support, old, StringComparison.OrdinalIgnoreCase)) k.Support = name;
                break;
            }
            case Tab.Part when _part >= 0 && _part < _def.Parts.Count: _def.Parts[_part].Name = name; break;
            case Tab.Action or Tab.Key when CurrentAction != null: CurrentAction.Name = name; break;
            default: return;
        }
        _dirty = true;
        SetStatus($"Renamed to '{name}'.");
    }

    // =====================================================================================================
    // Action loop
    // =====================================================================================================

    private void FireEvents(WeaponActionDefinition action, float from, float to)
    {
        foreach (var k in WeaponActions.Passed(action, from, to))
        {
            if (string.IsNullOrWhiteSpace(k.Event)) continue;
            string r = Sim.Apply(k.Event);
            SetStatus($"{action.Name} @ {k.Time:0.00} s: {k.Event} -> {r}");
        }
    }

    /// <summary>Plays the current action forward by <paramref name="dt"/> seconds (events fire as their keys pass).</summary>
    public void Advance(float dt)
    {
        if (CurrentAction is not { } a || dt <= 0f) return;
        float to = _time + dt;
        if (to < a.Duration)
        {
            FireEvents(a, _time, to);
            _time = to;
        }
        else
        {
            FireEvents(a, _time, a.Duration);
            if (a.Loop)
            {
                _time = MathF.Min(to - a.Duration, a.Duration);
                FireEvents(a, -1f, _time);
            }
            else { _time = a.Duration; _playing = false; }
        }
        _uiDirty = true;
    }

    /// <summary>Moves the playhead to the next / previous key. Forward runs the events passed; backward only moves the playhead.</summary>
    public void StepToKey(int dir)
    {
        if (CurrentAction is not { } a || a.Keys.Count == 0) return;
        _playing = false;
        if (dir > 0)
        {
            int next = a.Keys.FindIndex(k => k.Time > _time + 1e-4f);
            if (next < 0)
            {
                // Past the last key: wrap to the start (and run the first key's event).
                _time = 0f;
                _key = 0;
                FireEvents(a, -1f, 0f);
            }
            else
            {
                FireEvents(a, _time <= 0f && _key <= 0 ? (a.Keys[0].Time > 0f ? -1f : 0f) : _time, a.Keys[next].Time);
                _time = a.Keys[next].Time;
                _key = next;
            }
        }
        else
        {
            int prev = a.Keys.FindLastIndex(k => k.Time < _time - 1e-4f);
            _key = Math.Max(0, prev);
            _time = prev >= 0 ? a.Keys[prev].Time : 0f;
        }
        if (_tab == Tab.Key) RebuildProps();
        _uiDirty = true;
    }

    // =====================================================================================================
    // Viewport: weapon pose, hands, gizmo
    // =====================================================================================================

    /// <summary>The weapon's world pose this frame (its own frame's origin and rotation), with the action's cant.</summary>
    public bool TryGetWeaponPose(out Vector3D<double> origin, out Quaternion rotation)
    {
        origin = default;
        rotation = Quaternion.Identity;
        if (!_rigReady || !SkeletonHierarchy.IsAlive(_view.Preview)) return false;
        var frame = PoseAuthoring.GetRigFrame(_view.Preview);
        // Rig frame: +Z forward, +X the body's left. Low ready at the right hip, or up at the eye line.
        Vector3 hold = _sights ? new Vector3(-0.02f, 1.5f, 0.5f) : new Vector3(-0.17f, 1.26f, 0.42f);
        var sample = CurrentAction is { } a ? WeaponActions.Sample(a, _time) : default;
        Quaternion cant = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sample.Cant * MathF.PI / 180f);
        rotation = Quaternion.Normalize(Quaternion.Concatenate(cant, frame.Rotation));
        // Grip sits at the hold point.
        origin = frame.ToWorld(hold) - Vector3.Transform(_seatGrip, rotation).ToDouble();
        return true;
    }

    public Vector3D<double> WeaponToWorld(Vector3 local)
    {
        TryGetWeaponPose(out var o, out var r);
        return o + Vector3.Transform(local, r).ToDouble();
    }

    /// <summary>World pose of a socket.</summary>
    public bool TryGetSocketWorld(int index, out Vector3D<double> pos, out Quaternion rot)
    {
        pos = default; rot = Quaternion.Identity;
        if (index < 0 || index >= _def.Sockets.Count || !TryGetWeaponPose(out var o, out var w)) return false;
        var s = _def.Sockets[index];
        pos = o + Vector3.Transform(SocketLocal(s), w).ToDouble();
        rot = Quaternion.Normalize(Quaternion.Concatenate(s.Rotation, w));
        return true;
    }

    /// <summary>A socket's position in the weapon frame this frame (the action handle rides the slide).</summary>
    private Vector3 SocketLocal(WeaponSocketDefinition s)
    {
        Vector3 p = s.Position;
        if (s.Kind == WeaponSocketKind.ActionHandle && CurrentAction is { } a) p.Z -= WeaponActions.Sample(a, _time).Slide;
        return p;
    }

    /// <summary>Where the off hand is right now (the action's support target, blended between keys).</summary>
    public Vector3D<double> SupportTarget()
    {
        var frame = PoseAuthoring.GetRigFrame(_view.Preview);
        Vector3D<double> Target(string name)
        {
            if (string.Equals(name, "Pouch", StringComparison.OrdinalIgnoreCase)) return frame.ToWorld(new Vector3(0.22f, 1.0f, 0.05f));
            var s = name.Length > 0 ? _def.FindSocket(name) : _def.FindSocket(WeaponSocketKind.SupportHand);
            s ??= _def.FindSocket(WeaponSocketKind.SupportHand);
            return s != null ? WeaponToWorld(SocketLocal(s)) : WeaponToWorld(new Vector3(-0.035f, -0.03f, 0f));
        }
        if (CurrentAction is not { } a) return Target(string.Empty);
        var sample = WeaponActions.Sample(a, _time);
        var from = Target(sample.SupportFrom);
        var to = Target(sample.SupportTo);
        return from + (to - from) * sample.SupportBlend;
    }

    private void PoseWeapon()
    {
        if (!TryGetWeaponPose(out var origin, out var rot)) return;
        var sample = CurrentAction is { } a ? WeaponActions.Sample(a, _time) : default;

        // The saved model draws the weapon when it has one; the box parts then stay as editing guides (outlined, not drawn).
        bool modelDrawn = PoseModel(origin, rot);

        // Part entities (one cube each; rebuilt when a colour changes).
        while (_partEntities.Count > _def.Parts.Count)
        {
            if (SkeletonHierarchy.IsAlive(_partEntities[^1].Entity)) DespawnEntity(_partEntities[^1].Entity);
            _partEntities.RemoveAt(_partEntities.Count - 1);
        }
        for (int i = 0; i < _def.Parts.Count; i++)
        {
            var part = _def.Parts[i];
            if (i >= _partEntities.Count || _partEntities[i].Color != part.Color || !SkeletonHierarchy.IsAlive(_partEntities[i].Entity))
            {
                if (i < _partEntities.Count && SkeletonHierarchy.IsAlive(_partEntities[i].Entity)) DespawnEntity(_partEntities[i].Entity);
                var e = SpawnEntity();
                AddComponent(e, new TransformComponent { Scale = Vector3.Zero });
                uint mesh = _brushes.CubeMesh(part.Color);
                if (mesh != 0) AddComponent(e, new RenderMeshComponent { MeshId = mesh });
                if (i < _partEntities.Count) _partEntities[i] = (e, part.Color); else _partEntities.Add((e, part.Color));
            }
            Vector3 local = part.Position;
            Quaternion partRot = part.Rotation;
            bool visible = true;
            switch (part.Role)
            {
                case WeaponPartRole.Slide: local.Z -= sample.Slide; break;
                case WeaponPartRole.Magazine: local.Y -= sample.Magazine; visible = _def.Function.Kind != WeaponKind.Firearm || Sim.Firearm.MagazineInserted || sample.Magazine > 0f; break;
                case WeaponPartRole.Hammer: partRot = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.9f * sample.Hammer), partRot); break;
                case WeaponPartRole.String:
                    // Bow limbs bend toward the archer as the string comes back.
                    float bend = sample.Draw * 0.35f * MathF.Sign(part.Position.Y == 0 ? 1 : part.Position.Y);
                    partRot = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, bend), partRot);
                    local.Z -= sample.Draw * 0.06f;
                    break;
            }
            ref var t = ref _partEntities[i].Entity.Get<TransformComponent>();
            t.Position = origin + Vector3.Transform(local, rot).ToDouble();
            t.Rotation = Quaternion.Normalize(Quaternion.Concatenate(partRot, rot));
            t.Scale = visible && !modelDrawn ? part.Size : Vector3.Zero;
            t.WorldMatrix = t.LocalMatrix;
        }

        // Hands on the weapon through IK.
        if (!_view.Preview.Has<FabrikChainSourceComponent>()) return;
        ref var source = ref _view.Preview.Get<FabrikChainSourceComponent>();
        source.Chains ??= new List<FabrikChainSpec>();
        if (!_hands) { source.Chains.Clear(); return; }
        int gripIdx = _def.Sockets.FindIndex(s => s.Kind == WeaponSocketKind.Grip);
        Quaternion gripRot = rot;
        var gripPos = origin;
        if (gripIdx >= 0 && TryGetSocketWorld(gripIdx, out var gp, out var gr)) { gripPos = gp; gripRot = gr; }
        int supportIdx = _def.Sockets.FindIndex(s => s.Kind == WeaponSocketKind.SupportHand);
        Quaternion supportRot = supportIdx >= 0 && TryGetSocketWorld(supportIdx, out _, out var sr) ? sr : gripRot;
        SetHandChain(ref source, _def.HandBone, gripPos, gripRot);
        SetHandChain(ref source, _def.SupportBone, SupportTarget(), supportRot);
    }

    /// <summary>
    /// The hand's grip socket goes to the weapon socket's full transform when the rig gives the hand one (the authored
    /// chain's effector socket), so the preview's hands turn with the weapon as they do in game.
    /// </summary>
    private void SetHandChain(ref FabrikChainSourceComponent source, string bone, Vector3D<double> target, Quaternion rotation)
    {
        int i = source.Chains.FindIndex(c => c.EndEffectorBone == bone);
        if (i < 0)
        {
            var authored = _view.AuthoredChains.FirstOrDefault(c => c.EndEffectorBone == bone);
            bool has = authored.EndEffectorBone == bone;
            source.Chains.Add(new FabrikChainSpec
            {
                EndEffectorBone = bone,
                SourceBone = has ? authored.SourceBone ?? string.Empty : string.Empty,
                MaxChainLength = has && !string.IsNullOrEmpty(authored.SourceBone) ? authored.MaxChainLength : has && authored.MaxChainLength > 0 ? authored.MaxChainLength : 2,
                Iterations = 16,
                Tolerance = 0.0005f,
                TargetRotation = Quaternion.Identity,
                ResolvedEntities = new List<Entity>(4),
            });
            i = source.Chains.Count - 1;
            if (has)
            {
                var added = source.Chains[i];
                FabrikChainSpec.CopyTuning(authored, ref added);
                source.Chains[i] = added;
            }
        }
        var spec = source.Chains[i];
        spec.TargetPosition = target;
        spec.TargetRotation = rotation;
        spec.HasTargetRotation = spec.HasEffectorSocket;
        spec.TargetIsSocket = spec.HasEffectorSocket;
        source.Chains[i] = spec;
    }

    /// <summary>The gizmo edits the selected part on the Part tab, else the selected socket. Clicking a socket or part selects it.</summary>
    private void UpdateGizmoAndPicking()
    {
        if (!TryGetWeaponPose(out var origin, out var wrot)) return;
        var eye = CameraPosition;
        bool allow = !Input.IsMouseCapturedByUi;
        bool editingPart = _tab == Tab.Part && _part >= 0 && _part < _def.Parts.Count;
        bool editingSocket = !editingPart && _socket >= 0 && _socket < _def.Sockets.Count;

        if (editingPart || editingSocket)
        {
            Vector3 local = editingPart ? _def.Parts[_part].Position : _def.Sockets[_socket].Position;
            Quaternion lrot = editingPart ? _def.Parts[_part].Rotation : _def.Sockets[_socket].Rotation;
            var pos = origin + Vector3.Transform(local, wrot).ToDouble();
            var rot = Quaternion.Normalize(Quaternion.Concatenate(lrot, wrot));
            bool wasDragging = Gizmo.Dragging;
            if (Gizmo.Update(ref pos, ref rot, eye, allow))
            {
                Vector3 newLocal = Vector3.Transform((pos - origin).ToFloat(), Quaternion.Inverse(wrot));
                Quaternion newRot = Quaternion.Normalize(Quaternion.Concatenate(rot, Quaternion.Inverse(wrot)));
                if (editingPart) { _def.Parts[_part].Position = newLocal; _def.Parts[_part].Rotation = newRot; }
                else { _def.Sockets[_socket].Position = newLocal; _def.Sockets[_socket].Rotation = newRot; }
                _dirty = true;
                _uiDirty = true;
            }
            if (wasDragging && !Gizmo.Dragging) Reseat();
            if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
        }

        if (!allow || !Input.IsMouseButtonPressed(MouseButton.Left)) return;
        // Click a socket marker (within 12 px), else a part's box.
        Vector2 mouse = Input.MousePosition;
        int bestSocket = -1;
        float best = 12f;
        for (int i = 0; i < _def.Sockets.Count; i++)
        {
            if (!TryGetSocketWorld(i, out var sp, out _) || !EditorViewport.TryProject(sp, out var s, 100f)) continue;
            float d = Vector2.Distance(s, mouse);
            if (d < best) { best = d; bestSocket = i; }
        }
        if (bestSocket >= 0) { SelectSocket(bestSocket); return; }
        if (!EditorViewport.TryMouseRay(out var ro, out var rd)) return;
        int bestPart = -1;
        float bestT = float.MaxValue;
        for (int i = 0; i < _def.Parts.Count; i++)
        {
            var part = _def.Parts[i];
            var center = origin + Vector3.Transform(part.Position, wrot).ToDouble();
            var prot = Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, wrot));
            Vector3 o = Vector3.Transform((ro - center).ToFloat(), Quaternion.Inverse(prot));
            Vector3 d = Vector3.Transform(rd, Quaternion.Inverse(prot));
            if (Asswipe.Shared.Physics.BoneColliderMath.RayBox(o, d, part.Size * 0.5f, out float t, out _) && t < bestT) { bestT = t; bestPart = i; }
        }
        if (bestPart >= 0) SelectPart(bestPart);
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        if (!_rigReady || !TryGetWeaponPose(out var origin, out var wrot)) return;
        var pen = _view.Pen;
        var eye = CameraPosition;

        // Every socket as a small axis tripod (hidden stretches dotted), the selected one with the gizmo.
        for (int i = 0; i < _def.Sockets.Count; i++)
        {
            if (!TryGetSocketWorld(i, out var p, out var r)) continue;
            bool sel = i == _socket && _tab != Tab.Part;
            float len = Gizmo.WorldSize(p, eye) * (sel ? 0.35f : 0.22f);
            pen.Axes(p, r, len, sel ? 2.5f : 1.5f);
            pen.Point(p, _def.Sockets[i].Kind == WeaponSocketKind.SupportHand ? SupportColor : SocketColor, sel ? 8f : 6f);
            if (_def.Sockets[i].Kind == WeaponSocketKind.Muzzle)
                pen.Line(p, p + (Vector3.Transform(Vector3.UnitZ, r) * 0.6f).ToDouble(), new Vector4(1f, 0.3f, 0.3f, 0.8f), 1.5f);
        }

        // Selected part outline.
        if (_tab == Tab.Part && _part >= 0 && _part < _def.Parts.Count)
        {
            var part = _def.Parts[_part];
            var c = origin + Vector3.Transform(part.Position, wrot).ToDouble();
            var r = Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, wrot));
            Vector3 h = part.Size * 0.5f + new Vector3(0.002f);
            Vector3D<double> Corner(int k) => c + Vector3.Transform(new Vector3((k & 1) != 0 ? h.X : -h.X, (k & 2) != 0 ? h.Y : -h.Y, (k & 4) != 0 ? h.Z : -h.Z), r).ToDouble();
            for (int k = 0; k < 8; k++)
                for (int bit = 1; bit <= 4; bit <<= 1)
                    if ((k & bit) == 0) pen.Line(Corner(k), Corner(k | bit), OutlineColor, 2f);
        }

        // Melee tab: every hit shape (a point or the capsule of an edge between two sockets), the selected one lit.
        if (_tab == Tab.Melee) DrawHitShapes(pen);

        // Off-hand path of the current action (the support target sampled across it).
        if (CurrentAction is { } a && a.Keys.Count > 1)
        {
            float saved = _time;
            Vector3D<double> prev = default;
            for (int i = 0; i <= 24; i++)
            {
                _time = a.Duration * i / 24f;
                var p = SupportTarget();
                if (i > 0) pen.Line(prev, p, new Vector4(0.4f, 0.9f, 1f, 0.55f), 1.5f);
                prev = p;
            }
            _time = saved;
            pen.Point(SupportTarget(), SupportColor, 7f);
        }

        bool editingPart = _tab == Tab.Part && _part >= 0 && _part < _def.Parts.Count;
        if (editingPart)
        {
            var part = _def.Parts[_part];
            Gizmo.Draw(pen, origin + Vector3.Transform(part.Position, wrot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(part.Rotation, wrot)), eye);
        }
        else if (_socket >= 0 && _socket < _def.Sockets.Count)
        {
            var s = _def.Sockets[_socket];
            Gizmo.Draw(pen, origin + Vector3.Transform(s.Position, wrot).ToDouble(), Quaternion.Normalize(Quaternion.Concatenate(s.Rotation, wrot)), eye);
        }
    }

    private static readonly Vector4 ShapeColor = new(1f, 0.55f, 0.15f, 0.6f);
    private static readonly Vector4 ShapeActiveColor = new(1f, 0.95f, 0.2f, 1f);

    /// <summary>The weapon's hit shapes in the viewport: the swing's capsules and points, the selected one bright and thick.</summary>
    private void DrawHitShapes(Asswipe.Client.Graphics.Overlay.OverlayPen pen)
    {
        for (int i = 0; i < _def.HitShapes.Count; i++)
        {
            var h = _def.HitShapes[i];
            int a = _def.Sockets.FindIndex(s => string.Equals(s.Name, h.From, StringComparison.OrdinalIgnoreCase));
            if (a < 0 || !TryGetSocketWorld(a, out var pa, out _)) continue;
            var pb = pa;
            if (!h.IsPoint)
            {
                int b = _def.Sockets.FindIndex(s => string.Equals(s.Name, h.To, StringComparison.OrdinalIgnoreCase));
                if (b < 0 || !TryGetSocketWorld(b, out pb, out _)) continue;
            }
            bool active = i == _shape;
            var color = active ? ShapeActiveColor : ShapeColor;
            float width = active ? 3f : 1.5f;
            Vector3 axis = (pb - pa).ToFloat();
            axis = axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : Vector3.UnitY;
            Vector3 u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(axis, u);
            float r = h.Radius;
            if (!h.IsPoint)
            {
                // The sides of the capsule and rings at both ends and the middle.
                foreach (var d in new[] { u, -u, v, -v })
                    pen.Line(pa + (d * r).ToDouble(), pb + (d * r).ToDouble(), color, width);
            }
            foreach (var c in h.IsPoint ? new[] { pa } : new[] { pa, pb, pa + (pb - pa) * 0.5 })
                for (int k = 0; k < 16; k++)
                {
                    float a0 = k * MathF.Tau / 16f, a1 = (k + 1) * MathF.Tau / 16f;
                    pen.Line(c + ((u * MathF.Cos(a0) + v * MathF.Sin(a0)) * r).ToDouble(), c + ((u * MathF.Cos(a1) + v * MathF.Sin(a1)) * r).ToDouble(), color, width);
                }
            pen.Point(pa, color, active ? 8f : 5f);
            if (!h.IsPoint) pen.Point(pb, color, active ? 8f : 5f);
        }
    }

    // =====================================================================================================
    // Properties
    // =====================================================================================================

    private float S(float fine, float coarse) => _coarse ? coarse : fine;
    private static string Mm(float m) => $"{m * 1000f:0} mm";
    private static string Deg(float d) => $"{d:0} deg";

    // A sweep lands one of three kinds of blow: crushing (blunt), piercing (the penetrating arrow model) or hacking (the cutting blade model).
    private static readonly Asswipe.Shared.Combat.DamageType[] SweepDamages =
    {
        Asswipe.Shared.Combat.DamageType.Blunt, Asswipe.Shared.Combat.DamageType.Arrow, Asswipe.Shared.Combat.DamageType.Blade,
    };

    private static string SweepDamageName(Asswipe.Shared.Combat.DamageType t) => t switch
    {
        Asswipe.Shared.Combat.DamageType.Arrow or Asswipe.Shared.Combat.DamageType.Ballistic => "Piercing",
        Asswipe.Shared.Combat.DamageType.Blade => "Hacking",
        _ => "Crushing",
    };

    private static Asswipe.Shared.Combat.DamageType CycleSweepDamage(Asswipe.Shared.Combat.DamageType t, int dir)
    {
        int i = Array.IndexOf(SweepDamages, t);
        if (i < 0) i = t == Asswipe.Shared.Combat.DamageType.Ballistic ? 1 : 0;
        return SweepDamages[((i + dir) % SweepDamages.Length + SweepDamages.Length) % SweepDamages.Length];
    }

    private static T Cycle<T>(T value, int dir) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        int i = Array.IndexOf(values, value);
        return values[Wrap(i + dir, values.Length)];
    }

    private void AddVector(string name, Func<Vector3> get, Action<Vector3> set, float fine, float coarse, Func<float, string> show)
    {
        foreach (var (axis, unit) in new[] { ("X", Vector3.UnitX), ("Y", Vector3.UnitY), ("Z", Vector3.UnitZ) })
            _props.Add(new Prop($"{name} {axis}", () => show(Vector3.Dot(get(), unit)), d => set(get() + unit * d * S(fine, coarse)),
                x => set(get() + unit * (x - Vector3.Dot(get(), unit)))));
    }

    private void AddTurns(string name, Func<Quaternion> get, Action<Quaternion> set)
    {
        foreach (var (axis, unit) in new[] { ("pitch", Vector3.UnitX), ("yaw", Vector3.UnitY), ("roll", Vector3.UnitZ) })
            _props.Add(new Prop($"{name} {axis}", () => $"{Vector3.Dot(EulerDegrees(get()), unit):0.#} deg",
                d => set(Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(unit, d * S(5f, 15f) * MathF.PI / 180f), get()))),
                x =>
                {
                    // Typed angle: rebuild from Euler degrees with this axis replaced (same convention EulerDegrees reads).
                    var e = EulerDegrees(get());
                    e += unit * (x - Vector3.Dot(e, unit));
                    e *= MathF.PI / 180f;
                    set(Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(e.Y, e.X, e.Z)));
                }));
    }

    /// <summary>The Melee tab: how the weapon swings, the socket pair, and its hit shapes (points and edges between sockets).</summary>
    private void BuildMelee()
    {
        var m = _def.Melee ??= new WeaponMelee { Reach = _def.Function.Reach };
        _props.Add(new Prop("Damage type", () => m.DamageType.ToString(), d => m.DamageType = Cycle(m.DamageType, d)));
        _props.Add(new Prop("Mass", () => $"{m.MassKg:0.0#} kg", d => m.MassKg = MathF.Max(0.05f, m.MassKg + d * S(0.1f, 0.5f)), v => m.MassKg = MathF.Max(0.05f, v)));
        _props.Add(new Prop("Swing speed", () => $"{m.SwingSpeed:0.0} m/s", d => m.SwingSpeed = MathF.Max(1f, m.SwingSpeed + d * S(0.5f, 2f)), v => m.SwingSpeed = MathF.Max(1f, v)));
        _props.Add(new Prop("Damage x", () => $"{m.DamageMultiplier:0.00}", d => m.DamageMultiplier = MathF.Max(0f, m.DamageMultiplier + d * S(0.05f, 0.25f)), v => m.DamageMultiplier = MathF.Max(0f, v)));
        _props.Add(new Prop("Sharpness", () => $"{m.Sharpness:0.00}", d => m.Sharpness = Math.Clamp(m.Sharpness + d * S(0.05f, 0.2f), 0f, 1f), v => m.Sharpness = Math.Clamp(v, 0f, 1f)));
        _props.Add(new Prop("Reach", () => $"{m.Reach:0.00} m", d => m.Reach = MathF.Max(0.2f, m.Reach + d * S(0.05f, 0.2f)), v => m.Reach = MathF.Max(0.2f, v)));
        _props.Add(new Prop("Guard arc", () => Deg(_def.Function.GuardArcDegrees), d => _def.Function.GuardArcDegrees = Math.Clamp(_def.Function.GuardArcDegrees + d * S(5f, 20f), 10f, 360f), v => _def.Function.GuardArcDegrees = Math.Clamp(v, 10f, 360f)));
        ZoneKind Pair(int i) => i < m.SocketPair.Count ? m.SocketPair[i] : ZoneKind.Edge;
        void SetPair(int i, ZoneKind k) { while (m.SocketPair.Count <= i) m.SocketPair.Add(ZoneKind.Edge); m.SocketPair[i] = k; }
        _props.Add(new Prop("Blow socket", () => m.SocketPair.Count > 0 ? Pair(0).ToString() : "(by kind)", d => SetPair(0, Cycle(Pair(0), d))));
        _props.Add(new Prop("Thrust socket", () => m.SocketPair.Count > 1 ? Pair(1).ToString() : "(none)", d => SetPair(1, Cycle(Pair(1), d))));
        _props.Add(new Prop("Point count", () => _def.HitShapes.Count(x => x.IsPoint).ToString(), d => StepShapes(false, d)));
        _props.Add(new Prop("Edge count", () => _def.HitShapes.Count(x => !x.IsPoint).ToString(), d => StepShapes(true, d)));
        var shapes = _def.HitShapes;
        if (shapes.Count == 0) return;
        _shape = Math.Clamp(_shape, 0, shapes.Count - 1);
        _props.Add(new Prop("Hit shape", () => $"{shapes[_shape].Name} ({_shape + 1}/{shapes.Count})", d => { _shape = Wrap(_shape + d, shapes.Count); RebuildProps(); }));
        var h = shapes[_shape];
        string[] names = _def.Sockets.Select(x => x.Name).ToArray();
        string Next(string cur, int d, bool allowNone)
        {
            if (names.Length == 0) return string.Empty;
            int i = Array.FindIndex(names, n => string.Equals(n, cur, StringComparison.OrdinalIgnoreCase));
            int span = names.Length + (allowNone ? 1 : 0);
            int j = Wrap((allowNone ? i + 1 : i) + d, span);
            return allowNone ? (j == 0 ? string.Empty : names[j - 1]) : names[j];
        }
        _props.Add(new Prop("From socket", () => string.IsNullOrEmpty(h.From) ? "(none)" : h.From, d => h.From = Next(h.From, d, false)));
        _props.Add(new Prop("To socket", () => string.IsNullOrEmpty(h.To) ? "(point)" : h.To, d => h.To = Next(h.To, d, true)));
        _props.Add(new Prop("Radius", () => Mm(h.Radius), d => h.Radius = MathF.Max(0.002f, h.Radius + d * S(0.002f, 0.01f)), v => h.Radius = MathF.Max(0.002f, v)));
        _props.Add(new Prop("Shape damage", () => SweepDamageName(h.Damage), d => h.Damage = CycleSweepDamage(h.Damage, d)));
        _props.Add(new Prop("Remove shape", () => "removes the selected shape", _ => { shapes.RemoveAt(_shape); _shape = Math.Min(_shape, shapes.Count - 1); RebuildProps(); }));
    }

    /// <summary>Plus adds a point or an edge shape; minus removes the last one of that kind.</summary>
    private void StepShapes(bool edge, int d)
    {
        if (d > 0) { AddShape(edge); return; }
        int at = _def.HitShapes.FindLastIndex(x => x.IsPoint != edge);
        if (at < 0) return;
        _def.HitShapes.RemoveAt(at);
        _shape = Math.Clamp(_shape, 0, Math.Max(0, _def.HitShapes.Count - 1));
        RebuildProps();
    }

    private void AddShape(bool edge)
    {
        string first = _def.Sockets.Count > 0 ? _def.Sockets[Math.Max(0, _socket)].Name : string.Empty;
        string last = _def.Sockets.Count > 1 ? _def.Sockets[^1].Name : string.Empty;
        _def.HitShapes.Add(new WeaponHitShape
        {
            Name = UniqueName(edge ? "Edge" : "Point", _def.HitShapes.Select(x => x.Name)),
            From = first, To = edge ? last : string.Empty,
            Damage = _def.Melee?.DamageType ?? Asswipe.Shared.Combat.DamageType.Blade,
        });
        _shape = _def.HitShapes.Count - 1;
        RebuildProps();
    }

    private void RebuildProps()
    {
        _props.Clear();
        switch (_tab)
        {
            case Tab.Function:
            {
                var f = _def.Function;
                _props.Add(new Prop("Kind", () => f.Kind.ToString(), d => f.Kind = Cycle(f.Kind, d)));
                _props.Add(new Prop("Skeleton", () => string.IsNullOrEmpty(_def.Skeleton) ? "(box parts / model)" : _def.Skeleton, _ => { }));
                AddVector("Model position", () => _def.ModelPosition, v => _def.ModelPosition = v, 0.002f, 0.01f, Mm);
                AddTurns("Model rotation", () => _def.ModelRotation, q => _def.ModelRotation = q);
                AddVector("Model scale", () => _def.ModelScale, v => _def.ModelScale = Vector3.Max(v, new Vector3(0.01f)), 0.02f, 0.1f, x => $"{x:0.00}x");
                break;
            }
            case Tab.Melee:
                BuildMelee();
                break;
            case Tab.Ranged:
            {
                var f = _def.Function;
                if (f.Kind == WeaponKind.Firearm)
                {
                    _props.Add(new Prop("Action", () => f.Action.ToString(), d => f.Action = Cycle(f.Action, d)));
                    _props.Add(new Prop("Feed", () => f.Feed.ToString(), d => f.Feed = Cycle(f.Feed, d)));
                    _props.Add(new Prop("Trigger", () => f.Trigger.ToString(), d => f.Trigger = Cycle(f.Trigger, d)));
                    _props.Add(new Prop("Capacity", () => $"{f.Capacity} rounds", d => f.Capacity = Math.Clamp(f.Capacity + d * (_coarse ? 5 : 1), 1, 200), v => f.Capacity = Math.Clamp((int)MathF.Round(v), 1, 200)));
                    _props.Add(new Prop("Spare magazines", () => f.SpareMagazines.ToString(), d => f.SpareMagazines = Math.Clamp(f.SpareMagazines + d, 0, 20), v => f.SpareMagazines = Math.Clamp((int)MathF.Round(v), 0, 20)));
                    _props.Add(new Prop("Manual safety", () => f.ManualSafety ? "yes" : "no", _ => f.ManualSafety = !f.ManualSafety));
                    _props.Add(new Prop("Lock open on empty", () => f.LockOpenOnEmpty ? "yes" : "no", _ => f.LockOpenOnEmpty = !f.LockOpenOnEmpty));
                    _props.Add(new Prop("Start chambered", () => f.StartChambered ? "yes" : "no", _ => f.StartChambered = !f.StartChambered));
                    _props.Add(new Prop("Cycle time", () => $"{f.CycleTime:0.000} s", d => f.CycleTime = MathF.Max(0.01f, f.CycleTime + d * S(0.005f, 0.02f)), v => f.CycleTime = MathF.Max(0.01f, v)));
                    _props.Add(new Prop("Recoil pitch", () => $"{f.RecoilPitch:0.000} rad", d => f.RecoilPitch = MathF.Max(0f, f.RecoilPitch + d * S(0.005f, 0.02f)), v => f.RecoilPitch = MathF.Max(0f, v)));
                    _props.Add(new Prop("Recoil yaw", () => $"{f.RecoilYaw:0.000} rad", d => f.RecoilYaw = MathF.Max(0f, f.RecoilYaw + d * S(0.005f, 0.02f)), v => f.RecoilYaw = MathF.Max(0f, v)));
                    AddVector("Kick", () => f.Kick, v => f.Kick = v, 0.05f, 0.25f, x => $"{x:0.00} m/s");
                    _props.Add(new Prop("Muzzle rise", () => $"{f.Rise:0.0}", d => f.Rise = MathF.Max(0f, f.Rise + d * S(0.5f, 2f)), v => f.Rise = MathF.Max(0f, v)));
                }
                else if (f.Kind == WeaponKind.Bow)
                {
                    _props.Add(new Prop("Draw time", () => $"{f.DrawSeconds:0.00} s", d => f.DrawSeconds = MathF.Max(0.05f, f.DrawSeconds + d * S(0.05f, 0.2f)), v => f.DrawSeconds = MathF.Max(0.05f, v)));
                    _props.Add(new Prop("Draw length", () => Mm(f.DrawLength), d => f.DrawLength = MathF.Max(0.1f, f.DrawLength + d * S(0.01f, 0.05f)), v => f.DrawLength = MathF.Max(0.1f, v)));
                }
                else if (f.Kind == WeaponKind.Throwable)
                    _props.Add(new Prop("Throw speed", () => $"{f.ThrowSpeed:0.0} m/s", d => f.ThrowSpeed = MathF.Max(1f, f.ThrowSpeed + d * S(0.5f, 2f)), v => f.ThrowSpeed = MathF.Max(1f, v)));
                else _props.Add(new Prop("(not a ranged weapon)", () => "set the Kind on the Weapon tab", _ => { }));
                // Skeletal ranged weapons: the moving parts (slide, hammer, magazine) and the sockets follow bones of the mesh.
                foreach (var part in _def.Parts)
                    _props.Add(new Prop($"Bone: {part.Name}", () => string.IsNullOrEmpty(part.Bone) ? "(by role)" : part.Bone, _ => { }));
                foreach (var sk in _def.Sockets)
                    _props.Add(new Prop($"Bone: {sk.Name}", () => string.IsNullOrEmpty(sk.Bone) ? "(root)" : sk.Bone, _ => { }));
                break;
            }
            case Tab.Socket when _socket >= 0 && _socket < _def.Sockets.Count:
            {
                var s = _def.Sockets[_socket];
                _props.Add(new Prop("Kind", () => s.Kind.ToString(), d => s.Kind = Cycle(s.Kind, d)));
                AddVector("Position", () => s.Position, v => s.Position = v, 0.002f, 0.01f, Mm);
                AddTurns("Rotation", () => s.Rotation, q => s.Rotation = q);
                break;
            }
            case Tab.Part when _part >= 0 && _part < _def.Parts.Count:
            {
                var p = _def.Parts[_part];
                _props.Add(new Prop("Role", () => p.Role.ToString(), d => p.Role = Cycle(p.Role, d)));
                AddVector("Position", () => p.Position, v => p.Position = v, 0.002f, 0.01f, Mm);
                AddVector("Size", () => p.Size, v => p.Size = Vector3.Max(v, new Vector3(0.002f)), 0.002f, 0.01f, Mm);
                AddTurns("Rotation", () => p.Rotation, q => p.Rotation = q);
                foreach (var (ch, i) in new[] { ("red", 0), ("green", 1), ("blue", 2) })
                    _props.Add(new Prop($"Colour {ch}", () => $"{p.Color[i]:0.00}", d => { var c = p.Color; c[i] = Math.Clamp(c[i] + d * S(0.05f, 0.2f), 0f, 1f); p.Color = c; },
                        v => { var c = p.Color; c[i] = Math.Clamp(v, 0f, 1f); p.Color = c; }));
                break;
            }
            case Tab.Action when CurrentAction is { } a:
                void Stretch(float duration)
                {
                    // Stretches the keys with it, so the action keeps its shape.
                    float old = a.Duration;
                    a.Duration = MathF.Max(0.02f, duration);
                    float k = a.Duration / MathF.Max(1e-4f, old);
                    foreach (var key in a.Keys) key.Time *= k;
                    _time = MathF.Min(_time * k, a.Duration);
                }
                _props.Add(new Prop("Duration", () => $"{a.Duration:0.00} s", d => Stretch(a.Duration + d * S(0.05f, 0.2f)), Stretch));
                _props.Add(new Prop("Plays during", () => a.Step == FirearmStep.None ? (a.OnFire ? "each shot" : "(editor only)") : a.Step.ToString(),
                    d => a.Step = Cycle(a.Step, d)));
                _props.Add(new Prop("On fire", () => a.OnFire ? "yes" : "no", _ => a.OnFire = !a.OnFire));
                _props.Add(new Prop("Loop", () => a.Loop ? "yes" : "no", _ => a.Loop = !a.Loop));
                break;
            case Tab.Key when CurrentKey is { } k && CurrentAction is { } ka:
            {
                void MoveKey(float time)
                {
                    k.Time = Math.Clamp(time, 0f, ka.Duration);
                    WeaponActions.Normalize(ka);
                    _key = ka.Keys.IndexOf(k);
                    _time = k.Time;
                }
                _props.Add(new Prop("Time", () => $"{k.Time:0.00} s", d => MoveKey(k.Time + d * S(0.01f, 0.05f)), MoveKey));
                _props.Add(new Prop("Slide back", () => Mm(k.Slide), d => k.Slide = Math.Clamp(k.Slide + d * S(0.005f, 0.02f), 0f, 0.3f), v => k.Slide = Math.Clamp(v, 0f, 0.3f)));
                _props.Add(new Prop("Hammer", () => $"{k.Hammer:0.0}", d => k.Hammer = Math.Clamp(k.Hammer + d * 0.25f, 0f, 1f), v => k.Hammer = Math.Clamp(v, 0f, 1f)));
                _props.Add(new Prop("Cant", () => Deg(k.Cant), d => k.Cant = Math.Clamp(k.Cant + d * S(2f, 10f), -180f, 180f), v => k.Cant = Math.Clamp(v, -180f, 180f)));
                _props.Add(new Prop("Magazine drop", () => Mm(k.Magazine), d => k.Magazine = Math.Clamp(k.Magazine + d * S(0.005f, 0.02f), 0f, 0.5f), v => k.Magazine = Math.Clamp(v, 0f, 0.5f)));
                _props.Add(new Prop("Draw", () => $"{k.Draw:0.00}", d => k.Draw = Math.Clamp(k.Draw + d * 0.1f, 0f, 1f), v => k.Draw = Math.Clamp(v, 0f, 1f)));
                _props.Add(new Prop("Off hand at", () => string.IsNullOrEmpty(k.Support) ? "(SupportHand)" : k.Support, d =>
                {
                    var options = new List<string> { string.Empty };
                    options.AddRange(_def.Sockets.Select(s => s.Name));
                    options.Add("Pouch");
                    int i = options.FindIndex(o => string.Equals(o, k.Support ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                    k.Support = options[Wrap(i + d, options.Count)];
                }));
                _props.Add(new Prop("Event", () => string.IsNullOrEmpty(k.Event) ? "(none)" : k.Event, d =>
                {
                    int i = Array.FindIndex(KnownEvents, e => string.Equals(e, k.Event ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                    k.Event = KnownEvents[Wrap(i + d, KnownEvents.Length)];
                }));
                break;
            }
        }
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
        _uiDirty = true;
    }

    private static Vector3 EulerDegrees(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float sinp = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinp) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinp) : MathF.Asin(sinp);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * (180f / MathF.PI);
    }

    // =====================================================================================================
    // Save / UI
    // =====================================================================================================

    private void Save(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Weapon ids may use letters, digits, '_', '-' and '.'."); return; }
        _def.ID = id;
        foreach (var a in _def.Actions) WeaponActions.Normalize(a);
        try
        {
            string path = WeaponActions.Save(_def);
            Proto.RegisterDataPrototype(WeaponActions.Clone(_def));
            if (!_weaponIds.Contains(id)) { _weaponIds.Add(id); _weaponIds.Sort(StringComparer.OrdinalIgnoreCase); }
            _weaponIndex = Math.Max(0, _weaponIds.IndexOf(id));
            _dirty = false;
            SetStatus($"Saved '{id}' to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving weapon definition '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_weaponLabel, _def.ID + (_dirty ? " *" : "") + $"  ({_def.Function.Kind})" + EditorDropdowns.Arrow(_weaponDrop));
        SetText(_skeletonLabel, _def.Preview + EditorDropdowns.Arrow(_skelDrop));
        SetText(_modelLabel, (_def.Model.Length == 0 ? NoModel : Path.GetFileName(_def.Model)) + EditorDropdowns.Arrow(_modelDrop));
        SetText(_holdButton, _sights ? "At sights" : "Low ready");
        SetText(_handsButton, _hands ? "Hands on" : "Hands off");
        SetText(_socketLabel, _socket >= 0 && _socket < _def.Sockets.Count ? $"{_socket + 1}/{_def.Sockets.Count} {_def.Sockets[_socket].Name} ({_def.Sockets[_socket].Kind})" : $"- /{_def.Sockets.Count}");
        SetText(_partLabel, _part >= 0 && _part < _def.Parts.Count ? $"{_part + 1}/{_def.Parts.Count} {_def.Parts[_part].Name} ({_def.Parts[_part].Role})" : $"- /{_def.Parts.Count}");
        SetText(_spaceButton, Gizmo.Local ? "Local" : "World");
        SetText(_snapButton, _snap == 0 ? "Snap off" : _snap == 1 ? "5mm/5deg" : "1cm/15deg");
        SetText(_stepButton, _coarse ? "coarse" : "fine");
        foreach (var (tab, button) in _tabButtons)
            if (button.IsAlive() && button.Has<WidgetStateColorsComponent>())
                button.Get<WidgetStateColorsComponent>().Normal = tab == _tab ? new Vector4(0.16f, 0.30f, 0.20f, 1f) : new Vector4(0.16f, 0.16f, 0.18f, 1f);

        if (CurrentAction is { } a)
        {
            SetText(_actionLabel, $"{_action + 1}/{_def.Actions.Count} {a.Name}");
            var k = CurrentKey;
            string bound = a.Step != FirearmStep.None ? $"plays during {a.Step}" : a.OnFire ? "plays on each shot" : "editor only";
            SetText(_timeLabel, $"t {_time:0.00} / {a.Duration:0.00} s  x{_speed:0.##}  {bound}\n" +
                (k != null ? $"key {_key + 1}/{a.Keys.Count} @ {k.Time:0.00} s  {(string.IsNullOrEmpty(k.Event) ? "" : "event " + k.Event)}" : "no keys"));
            SetText(_keyLabel, k != null ? $"{_key + 1}/{a.Keys.Count} @ {k.Time:0.00} s" : "-");
            SetText(_playButton, _playing ? "Pause" : "Play");
            SetText(_loopButton, a.Loop ? "Loop on" : "Loop off");
        }
        else
        {
            SetText(_actionLabel, "(no actions)");
            SetText(_timeLabel, "");
            SetText(_keyLabel, "-");
        }
        SetText(_stateLabel, Sim.Describe() + (Sim.LastEvent.Length > 0 ? "\nlast: " + Sim.LastEvent : ""));
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
