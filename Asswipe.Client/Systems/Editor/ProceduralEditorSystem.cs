using Asswipe.Shared.Editor;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.YAML;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;
using Prop = Asswipe.Client.Systems.UI.PropertyTable.Row;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Live Procedural Motion Editor (<c>Editor Selector &gt; Procedural Motion Editor</c>):
/// loads any rigged entity mesh onto an isolated 3D treadmill stage, drives every procedural motion preset
/// (Idle, Walk, Jog, Run, Crouch, Crouch-Move, Front Crawl, Back Crawl, Dive-Leap -&gt; Hand-Catch -&gt; Roll,
/// 360° Continuous Roll Sweep, Inverted Gymnast Hand-Push Exit, and Handstand), and exposes every numeric variable
/// in <see cref="ProceduralMotionConfigComponent"/> and <see cref="CombatMovementComponent"/> for real-time tuning.
/// </summary>
public sealed class ProceduralEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private ProceduralAnimationSystem _procedural = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private WeaponGripSystem _weaponGrips = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private ScabbardPhysicsSystem _scabbards = default!;
    [Dependency] private WeaponSlingSystem _slings = default!;

    public const string ScreenId = "ProceduralEditor";
    public const string DefaultPrototype = "PlayerCharacter";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5800.0, 0.0);

    public enum PreviewMode
    {
        WeaponAds,
        WeaponLowReady,
        WeaponHighReady,
        WeaponHipfire,
        WeaponRelaxedCarry,
        WeaponPatrolSling,
        WeaponBackSling,
        WeaponShoulderSling,
        WeaponDonSling,
        WeaponSwimToBack,
        SwordNamelessGuard,
        SwordWestVomTag,
        SwordWestOchs,
        SwordWestPflug,
        SwordWestAlber,
        SwordWestHalfSword,
        SwordWestZornhau,
        SwordWestZwerchhau,
        SwordWestMordhau,
        SwordEastChudan,
        SwordEastJodan,
        SwordEastHasso,
        SwordEastShomenUchi,
        SwordEastKoteUchi,
        SwordIaidoNukitsuke,
        SwordIaidoNoto,
        SwordWestDraw,
        SwordWestStow,
        UnarmedNamelessGuard,
        UnarmedBoxingGuard,
        UnarmedBoxingCross,
        UnarmedMuayThaiRoundhouse,
        UnarmedMuayThaiTeep,
        UnarmedSpinningBackKick,
        ClinchUnderhook,
        ClinchHipThrowOGoshi,
        ClinchSeoiNage,
        ClinchOsotoGari,
        ClinchFootSweep,
        ClinchDoubleLeg,
        ClinchThaiKnee,
        AirFrontFlip,
        AirBackFlip,
        AirSideFlip,
        AirFreefallArch,
        AirPreImpactBrace,
        ZeroGFloat,
        FallFlail,
        FallHeadShield,
        FallUkemiBrace,
        SwimBreaststroke,
        SwimSidestroke,
        SwimTread,
        SwimUnderwater,
        SwimFlail,
        LedgeClamber,
        LedgeHang,
        ExteriorClimb,
        CrawlMgsvAds,
        CrawlBarrelRoll,
        PoleSwingLache,
        PoleCornerWhip,
        PoleClimb,
        TrussInteriorCrawl,
        UnderBeamSloth,
        ExternalForceCling,
        SlipFlailCatch,
        VaultSpeed,
        VaultKong,
        VaultLazy,
        VaultDash,
        VaultSafety,
        WallRunHoriz,
        WallScramble,
        WallTicTac,
        JumpVertical,
        JumpRunning,
        JumpHighDrop,
        Pivot180,
        BrakeStop,
        DolphinDive,
        CrouchSlide,
        CrouchRun,
        DiveLeapRoll,
        InvertedHandPush,
        Roll360Sweep,
        ProneToStand,
        StandToProne,
        SupineToStand,
        StandToSupine,
        ProneSupineFlip,
        FrontCrawl,
        WalkCrawl,
        BackCrawl,
        ProneIdle,
        SupineIdle,
        Walk,
        Jog,
        Run,
        Crouch,
        CrouchWalk,
        Handstand,
        Idle,
    }

    public enum ParamCategory
    {
        All,
        Parkour,
        Jump,
        MgsvControl,
        DiveAndRoll,
        HandPushExit,
        RightingAndCrawl,
        GaitAndCrouch,
        MovementPhysics,
    }

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private PropertyTable? _table;
    private EditorDropdowns? _drops;
    private Entity _status, _protoLabel, _modeLabel, _catLabel, _propTable, _readout, _helpLabel;
    private Entity _pauseButton, _speedButton, _overlayButton, _headingButton, _testSpeedButton;
    private int _helpRevision = -1;

    private Entity _preview = Entity.Null;
    private Entity _previewSword = Entity.Null;
    private HolsterSlot? _previewSwordHolster;
    private bool _previewSwordSpawned;
    private Entity _previewRifle = Entity.Null;
    private Entity _previewRifleSling = Entity.Null;
    private string _previewProto = string.Empty;
    private bool _rigReady;
    private readonly List<string> _protoIds = new();
    private readonly List<Entity> _allBones = new();
    private readonly List<Prop> _props = new();
    private int _propIndex;

    private PreviewMode _mode = PreviewMode.DiveLeapRoll;
    private ParamCategory _category = ParamCategory.All;
    private bool _paused;
    private bool _stepOnce;
    private bool _showOverlay = true;
    private float _speedScale = 1.0f;
    private float _testSpeed = 3.8f;
    private float _headingDeg;
    private float _modeTimer;
    private float _treadmillScroll;
    private Vector3 _simVel = Vector3.Zero;
    private float _jumpSimY;
    private float _jumpSimVUp;
    private float _jumpPreviewMirror = 1f;
    private bool _jumpHighDropLaunched;
    private string _statusText = string.Empty;
    private bool _uiDirty = true;

    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private static readonly float[] SpeedPresets = [1.0f, 0.5f, 0.25f, 0.10f];
    private static readonly float[] TestSpeedPresets = [2.0f, 3.8f, 5.8f, 7.5f];
    private static readonly float[] HeadingPresets = [0f, 45f, 90f, 135f, 180f, -90f, -45f];

    private static readonly Vector4 GridColor = new(0.28f, 0.34f, 0.42f, 0.45f);
    private static readonly Vector4 GridAxisZ = new(0.25f, 0.75f, 1.0f, 0.75f);
    private static readonly Vector4 ComColor = new(0.15f, 0.95f, 1.0f, 1.0f);
    private static readonly Vector4 ContactColor = new(0.20f, 1.0f, 0.40f, 0.95f);
    private static readonly Vector4 AirColor = new(1.0f, 0.75f, 0.20f, 0.85f);
    private static readonly Vector4 PoleColor = new(0.95f, 0.30f, 1.0f, 0.85f);
    private static readonly Vector4 BoneColor = new(0.75f, 0.80f, 0.88f, 0.35f);

    private float _forcedPhase = -1f;
    private float _forcedActionTime = -1f;
    private bool _captureHideUi;

    public bool IsReadyForCapture => _rigReady && SkeletonHierarchy.IsAlive(_preview);

    public string CaptureDiagSummary()
    {
        if (!SkeletonHierarchy.IsAlive(_preview)) return "dead";
        var bm = SkeletonHierarchy.BoneMap(_preview);
        Vector3D<double> rp = _preview.Has<TransformComponent>() ? _preview.Get<TransformComponent>().Position : Vector3D<double>.Zero;
        Vector3 P(string n) => bm.TryGetValue(n, out var e) && SkeletonHierarchy.IsAlive(e)
            ? (SkeletonHierarchy.ComputeWorldMatrix(e).GetTranslation() - rp).ToFloat() : Vector3.Zero;
        var mv = _preview.Has<CombatMovementComponent>() ? _preview.Get<CombatMovementComponent>() : default;
        var lc = _preview.Has<ProceduralLocomotionComponent>() ? _preview.Get<ProceduralLocomotionComponent>() : default;
        Vector3 hp = P("hips"), ch = P("chest"), hd = P("head"), kl = P("shin.L"), kr = P("shin.R"), fl = P("foot.L"), fr = P("foot.R");
        float torsoDeg = MathF.Atan2(ch.Z - hp.Z, ch.Y - hp.Y) * (180f / MathF.PI);
        return $"crouch={mv.Crouch:0.00} duck={mv.Intent.Duck} rest={mv.CrouchRest:0.00} cvel={mv.CrouchVelocity:0.00} mode={mv.Mode} gnd={mv.Grounded} spd={lc.SmoothedSpeed:0.00} str={lc.StrideAmount:0.00} hip={hp.Y:0.00} torso={torsoDeg:0.0}deg hd=({hd.Y:0.00},{hd.Z:0.00}) kL={kl.Y:0.00} kR={kr.Y:0.00} fL=({fl.Y:0.00},{fl.Z:0.00}) fR=({fr.Y:0.00},{fr.Z:0.00})";
    }

    /// <summary>Configures an isolated, clean side/rear reference capture frame in the Procedural Motion Editor.</summary>
    public void SetCapturePose(
        PreviewMode mode, float yaw, float pitch, float distance, Vector3 focusOffset,
        float forcedCyclePhase = -1f, float forcedActionTime = -1f, bool hideUi = true, float forcedLeadSign = 1f)
    {
        _mode = mode;
        _modeTimer = forcedActionTime >= 0f ? forcedActionTime : 0.01f;
        _forcedPhase = forcedCyclePhase;
        _forcedActionTime = forcedActionTime;
        _captureHideUi = hideUi;
        _paused = false;
        _showOverlay = false;
        _view.Yaw = yaw;
        _view.Pitch = pitch;
        _view.Distance = distance;
        _view.FocusOffset = focusOffset;
        if (hideUi && _root.IsAlive() && _root.Has<WidgetComponent>())
        {
            ref var w = ref _root.Get<WidgetComponent>();
            w.Visible = false;
        }
        // Snap locomotion/posture smoothers immediately so high-FPS captures show the exact settled pose (zero bleed from previous mode)!
        if (SkeletonHierarchy.IsAlive(_preview) && _preview.Has<CombatMovementComponent>())
        {
            ref var mv = ref _preview.Get<CombatMovementComponent>();
            float snapSpd = mode switch
            {
                PreviewMode.Walk => mv.WalkSpeed,
                PreviewMode.Jog => (mv.WalkSpeed + mv.RunSpeed) * 0.5f,
                PreviewMode.Run => mv.RunSpeed,
                PreviewMode.CrouchWalk => mv.WalkSpeed * 0.52f,
                PreviewMode.CrouchRun => 3.85f,
                PreviewMode.WalkCrawl => 0.62f,
                PreviewMode.FrontCrawl => 1.08f,
                _ => 0f,
            };
            bool snapCrouch = mode is PreviewMode.Crouch or PreviewMode.CrouchWalk or PreviewMode.CrouchRun;
            bool snapCrawl = mode is PreviewMode.FrontCrawl or PreviewMode.WalkCrawl or PreviewMode.BackCrawl or PreviewMode.ProneIdle or PreviewMode.SupineIdle;
            _simVel = Vector3.UnitZ * snapSpd;
            mv.Velocity = _simVel;
            mv.Crouch = snapCrouch ? 1f : 0f;
            mv.CrouchVelocity = 0f;
            mv.Intent.Duck = snapCrouch;
            mv.SlowWalkActive = mode == PreviewMode.WalkCrawl;
            mv.CrawlHeld = snapCrawl;
            mv.CrawlWeight = snapCrawl ? 1f : 0f;
            mv.CrawlSupine = mode is PreviewMode.BackCrawl or PreviewMode.SupineIdle;
            mv.CrawlSupineBlend = mv.CrawlSupine ? 1f : 0f;
            mv.ProneSettleBlend = mode == PreviewMode.ProneIdle ? 1f : 0f;
            mv.Tilt = Vector2.Zero;
            _procedural.PreviewAirGroundDist.Remove(_preview);
            _procedural.PreviewFallRecovery.Remove(_preview);
            _procedural.ResetAirPreviewBlend(_preview);
            _scabbards.ResetWearer(_preview);
            _slings.ResetWearer(_preview);
            if (_preview.Has<CombatStyleComponent>())
            {
                ref var cs = ref _preview.Get<CombatStyleComponent>();
                cs.PreviewOverride = IsCombatPreviewMode(mode);
                if (cs.PreviewOverride)
                    ConfigureCombatPreviewStyle(ref cs, mode, forcedCyclePhase >= 0f ? forcedCyclePhase : 0.45f);
            }
            if (IsWeaponHandlingPreviewMode(mode))
            {
                if (!_preview.Has<WeaponHandlingComponent>())
                    AddComponent(_preview, WeaponHandlingComponent.Default);
                ref var wh = ref _preview.Get<WeaponHandlingComponent>();
                ConfigureWeaponHandlingPreview(ref wh, mode, forcedCyclePhase >= 0f ? forcedCyclePhase : 0.45f);
            }
            else if (_preview.Has<WeaponHandlingComponent>())
            {
                ref var wh = ref _preview.Get<WeaponHandlingComponent>();
                wh.PreviewOverride = false;
                wh.CarryPosture = WeaponCarryPosture.None;
                wh.ActiveAction = WeaponHandlingAction.None;
                wh.HasSolvedWeaponPose = false;
            }
            SyncPreviewSword(IsSwordPreviewMode(mode));
            SyncPreviewRifle(IsWeaponHandlingPreviewMode(mode), IsSlingPreviewMode(mode));
            bool isAirFlip = mode is PreviewMode.AirFrontFlip or PreviewMode.AirBackFlip or PreviewMode.AirSideFlip;
            bool isAirOther = mode is PreviewMode.AirFreefallArch or PreviewMode.AirPreImpactBrace or PreviewMode.ZeroGFloat or PreviewMode.FallFlail or PreviewMode.FallHeadShield or PreviewMode.FallUkemiBrace;
            if (isAirFlip || isAirOther)
            {
                mv.Grounded = false;
                mv.Crouch = 0f;
                mv.CrawlHeld = false;
                mv.CrawlWeight = 0f;
                if (isAirFlip)
                {
                    mv.Mode = MovementMode.Airborne;
                    mv.Maneuver = Maneuver.AirFlip;
                    mv.RollPhase = forcedCyclePhase >= 0f ? forcedCyclePhase : 0.45f;
                    mv.RollHeading = mode == PreviewMode.AirBackFlip ? MathF.PI : (mode == PreviewMode.AirSideFlip ? MathF.PI * 0.5f : 0f);
                    mv.FlipFromRoll = false;
                    mv.Velocity = Vector3.Zero;
                }
                else if (mode == PreviewMode.ZeroGFloat)
                {
                    mv.Mode = MovementMode.Float;
                    mv.Maneuver = Maneuver.None;
                    mv.Velocity = Vector3.Zero;
                }
                else if (mode is PreviewMode.AirFreefallArch or PreviewMode.AirPreImpactBrace)
                {
                    mv.Mode = MovementMode.Airborne;
                    mv.Maneuver = Maneuver.None;
                    mv.Velocity = new Vector3(0f, -15.5f, 0f);
                    _procedural.PreviewAirGroundDist[_preview] = mode == PreviewMode.AirPreImpactBrace ? 1.6f : 50f;
                }
                else
                {
                    mv.Mode = MovementMode.Airborne;
                    mv.Maneuver = Maneuver.None;
                    mv.Velocity = Vector3.Zero;
                    _procedural.PreviewFallRecovery[_preview] = new ParametricFallRecoveryInput
                    {
                        Time = forcedCyclePhase >= 0f ? forcedCyclePhase * 1.2f : 0.3f,
                        FlailWeight = mode == PreviewMode.FallFlail ? 1f : 0f,
                        ProtectHeadWeight = mode == PreviewMode.FallHeadShield ? 0.5f : 0f,
                        FaceShieldWeight = mode == PreviewMode.FallHeadShield ? 0.6f : 0f,
                        BraceWeight = mode == PreviewMode.FallUkemiBrace ? 1f : 0f,
                        ImpactDirChar = mode == PreviewMode.FallUkemiBrace && forcedCyclePhase > 0.5f ? -Vector3.UnitZ : Vector3.UnitZ,
                    };
                }
            }
            if (_preview.Has<SwimPoseStateComponent>())
            {
                ref var sw = ref _preview.Get<SwimPoseStateComponent>();
                bool isSwim = mode is PreviewMode.SwimBreaststroke or PreviewMode.SwimSidestroke or PreviewMode.SwimTread or PreviewMode.SwimUnderwater or PreviewMode.SwimFlail;
                sw.PreviewOverride = isSwim;
                sw.Weight = isSwim ? new Vector2(1f, 0f) : Vector2.Zero;
                sw.Stroking = mode is PreviewMode.SwimBreaststroke or PreviewMode.SwimSidestroke or PreviewMode.SwimUnderwater ? new Vector2(1f, 0f) : Vector2.Zero;
                sw.Aside = mode == PreviewMode.SwimSidestroke ? new Vector2(1f, 0f) : Vector2.Zero;
                sw.Submerged = mode == PreviewMode.SwimUnderwater ? 1f : 0f;
                sw.Down = mode == PreviewMode.SwimUnderwater ? new Vector2(28f * (MathF.PI / 180f), 0f) : Vector2.Zero;
                sw.Flailing = mode == PreviewMode.SwimFlail ? new Vector2(1f, 0f) : Vector2.Zero;
                if (isSwim)
                {
                    mv.Mode = MovementMode.Swim;
                    mv.Grounded = false;
                    if (forcedCyclePhase >= 0f)
                        sw.Tread = sw.Stroke = sw.Flail = forcedCyclePhase;
                }
            }
            if (_preview.Has<ProceduralLocomotionComponent>())
            {
                ref var l = ref _preview.Get<ProceduralLocomotionComponent>();
                l.MoveSpeed = snapSpd;
                l.SmoothedSpeed = snapSpd;
                l.StrideAmount = snapSpd > 0.1f ? 1f : 0f;
                l.Sneak = mv.Crouch;
                l.IdleLeadSign = forcedLeadSign < 0f ? -1f : 1f;
                if (forcedCyclePhase >= 0f) l.CurrentPhase = forcedCyclePhase;
            }
        }
    }

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, PreviewOrigin, "EditorOverlayDot");
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null || _preview != Entity.Null) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        if (SkeletonHierarchy.IsAlive(_preview) && !_rigReady) TryInitializeRig();

        PollEditorHotkeys();
        _view.UpdateCamera(blockMouse: false);

        if (_rigReady && SkeletonHierarchy.IsAlive(_preview))
        {
            float rawDt = Math.Clamp(deltaTime, 0f, 0.05f);
            float simDt = _paused ? (_stepOnce ? 1f / 60f : 0f) : rawDt * _speedScale;
            _stepOnce = false;
            StepPreviewSimulation(simDt);
            if (_forcedPhase >= 0f && _preview.Has<ProceduralLocomotionComponent>())
            {
                ref var l = ref _preview.Get<ProceduralLocomotionComponent>();
                l.CurrentPhase = _forcedPhase;
                l.PendingTravel = 0f;
            }
            if (_forcedActionTime >= 0f)
                _modeTimer = _forcedActionTime;
        }

        Edits.Update(busy: !_rigReady);
        if (!_captureHideUi) DrawOverlay();

        _uiDirty |= _rigReady;
        if (_uiDirty) RefreshUi();
        _drops?.Sync();
        _table?.Sync(_propTable, _props, _propIndex);
    }

    // =========================================================================================================
    // Attach / Detach / Load Prototype (keeping procedural components live!)
    // =========================================================================================================

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _protoLabel = Proto.FindWidget(root, "ProtoLabel");
        _modeLabel = Proto.FindWidget(root, "ModeLabel");
        _catLabel = Proto.FindWidget(root, "CategoryLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        _readout = Proto.FindWidget(root, "ReadoutLabel");
        _helpLabel = Proto.FindWidget(root, "HelpLabel");
        _pauseButton = Proto.FindWidget(root, "PauseButton");
        _speedButton = Proto.FindWidget(root, "SpeedButton");
        _overlayButton = Proto.FindWidget(root, "OverlayButton");
        _headingButton = Proto.FindWidget(root, "HeadingButton");
        _testSpeedButton = Proto.FindWidget(root, "TestSpeedButton");
        _helpRevision = -1;

        (_table ??= new PropertyTable(Proto, _interaction, "proc", visibleRows: 22, nameWidth: 168f, valueWidth: 138f)).Detach();
        (_drops ??= MakeDropdowns()).Attach(root);

        _protoIds.Clear();
        foreach (var id in _view.MeshPrototypeIds())
        {
            var proto = Proto.TryGetEntityPrototype(id);
            if (proto != null && proto.Components.Keys.Any(k => string.Equals(k, "ProceduralLocomotion", StringComparison.OrdinalIgnoreCase)))
                _protoIds.Add(id);
        }
        if (_protoIds.Count == 0) _protoIds.AddRange(_view.MeshPrototypeIds());

        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();
        _view.Yaw = 1.15f; // Crisp 3/4 side view so dive-leap, M-arch, crouch, and roll profiles read immediately!
        _view.Pitch = 0.22f;
        _view.Distance = 3.4f;
        _view.FocusOffset = new Vector3(0f, 0.92f, 0f);

        string initial = _previewProto.Length > 0 && _protoIds.Contains(_previewProto) ? _previewProto
            : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype
            : _protoIds.Contains("HumanBody") ? "HumanBody"
            : _protoIds.FirstOrDefault() ?? string.Empty;

        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No rigged entity prototype found.");
        _uiDirty = true;
    }

    private void Detach()
    {
        DespawnPreview();
        _view.Close();
        _drops?.Detach();
        _table?.Detach();
        _root = Entity.Null;
        _overlay = Entity.Null;
        _rigReady = false;
        _allBones.Clear();
    }

    private void DespawnPreview()
    {
        SyncPreviewSword(false);
        SyncPreviewRifle(false, false);
        if (SkeletonHierarchy.IsAlive(_preview)) DespawnEntity(_preview);
        _preview = Entity.Null;
        _rigReady = false;
        _allBones.Clear();
    }

    private void LoadPrototype(string id)
    {
        if (!Proto.HasEntityPrototype(id))
        {
            SetStatus($"Unknown prototype '{id}'.");
            return;
        }
        DespawnPreview();
        Entity e = Proto.SpawnFromPrototype(id);
        if (!SkeletonHierarchy.IsAlive(e))
        {
            SetStatus($"Failed to spawn '{id}'.");
            return;
        }

        if (!e.Has<TransformComponent>()) AddComponent(e, new TransformComponent());
        ref var tr = ref e.Get<TransformComponent>();
        tr.Position = _view.Origin;
        tr.Rotation = Quaternion.Identity;
        tr.Scale = Vector3.One;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
        if (!e.Has<AnimatedRigComponent>()) AddComponent(e, new AnimatedRigComponent());
        if (!e.Has<ProceduralMotionConfigComponent>()) AddComponent(e, ProceduralMotionConfigComponent.Default);
        if (!e.Has<CombatMovementComponent>()) AddComponent(e, new CombatMovementComponent { Grounded = true });
        if (e.Has<PlayerComponent>()) RemoveComponent<PlayerComponent>(e);
        if (e.Has<CharacterRigComponent>()) RemoveComponent<CharacterRigComponent>(e);

        ref var mv = ref e.Get<CombatMovementComponent>();
        mv.EditorPreview = true;
        mv.PlayerControlled = false;
        mv.Initialized = true;
        mv.Grounded = true;
        mv.Mode = MovementMode.Free;
        mv.Yaw = 0f;
        mv.Velocity = Vector3.Zero;

        // Disable world raycast surface snapping on the floating editor stage so feet stick cleanly to the stage plane Y=0!
        if (e.Has<ProceduralLocomotionComponent>())
        {
            ref var loco = ref e.Get<ProceduralLocomotionComponent>();
            if (loco.Surface != null) loco.Surface.Enabled = false;
        }

        _preview = e;
        _previewProto = id;
        Edits.Reset();
        _rigReady = false;
        _modeTimer = 0f;
        _treadmillScroll = 0f;
        _simVel = Vector3.Zero;
        SetStatus($"Loaded '{id}' — edit any variable on the right to see live updates.");
        RebuildProps();
    }

    private void TryInitializeRig()
    {
        if (!_preview.Has<SkeletonComponent>()) return;
        var rootBone = _preview.Get<SkeletonComponent>().RootBone;
        if (!SkeletonHierarchy.IsAlive(rootBone)) return;

        _allBones.Clear();
        var map = SkeletonHierarchy.BoneMap(_preview);
        foreach (var b in map.Values) _allBones.Add(b);
        _rigReady = _allBones.Count > 0;
        if (_rigReady) RestartMode();
    }

    // =========================================================================================================
    // Live Virtual Treadmill & Procedural Motion Driver
    // =========================================================================================================

    private void RestartMode()
    {
        _modeTimer = 0f;
        if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<CombatMovementComponent>()) return;
        ref var mv = ref _preview.Get<CombatMovementComponent>();
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.RollAngle = 0f;
        mv.RollSubPhase = 0f;
        mv.Handstand = HandstandPhase.None;
        mv.HandstandTime = 0f;
        mv.CrawlHeld = false;
        mv.CrawlSupine = false;
        mv.CrawlWeight = 0f;
        mv.CrawlSupineBlend = 0f;
        mv.CrawlAiming = false;
        mv.CrawlAimYawRad = 0f;
        mv.CrawlBarrelRolling = false;
        mv.CrawlBarrelRollTime = 0f;
        mv.PostureTransition = PostureTransition.None;
        mv.PosturePhase = 0f;
        mv.PostureMirror = 1f;
        mv.PostureEndInCrouch = false;
        mv.LocoAction = LocomotionAction.None;
        mv.LocoActionTime = 0f;
        mv.JumpPhase = JumpPhase.None;
        mv.JumpPhaseTime = 0f;
        mv.JumpImpactSpeed = 0f;
        mv.JumpTakeoffSpeed = 0f;
        mv.VaultKind = VaultKind.None;
        mv.VaultTime = 0f;
        mv.VaultAnchorWorld = Vector3D<double>.Zero;
        mv.TicTacTimer = 0f;
        mv.WallRunTravel = 0f;
        mv.WallSide = 1f;
        mv.WallIsFront = false;
        mv.PoleKind = PoleActionKind.None;
        mv.PoleAngle = 0f;
        mv.PoleAngularVel = 0f;
        mv.PoleClimbTravel = 0f;
        mv.PoleKipPhase = 0f;
        mv.Mode = MovementMode.Free;
        _procedural.PreviewAirGroundDist.Remove(_preview);
        _procedural.PreviewFallRecovery.Remove(_preview);
        if (_preview.Has<CombatStyleComponent>())
        {
            ref var cs = ref _preview.Get<CombatStyleComponent>();
            cs.PreviewOverride = IsCombatPreviewMode(_mode);
            cs.ActiveTechnique = CombatTechniqueKind.None;
            cs.TechniquePhase = 0f;
            cs.ClinchMove = CombatTechniqueKind.None;
        }
        SyncPreviewSword(IsSwordPreviewMode(_mode));
        SyncPreviewRifle(IsWeaponHandlingPreviewMode(_mode), IsSlingPreviewMode(_mode));
        if (_preview.Has<WeaponHandlingComponent>() && !IsWeaponHandlingPreviewMode(_mode))
        {
            ref var wh = ref _preview.Get<WeaponHandlingComponent>();
            wh.PreviewOverride = false;
            wh.CarryPosture = WeaponCarryPosture.None;
            wh.ActiveAction = WeaponHandlingAction.None;
            wh.HasSolvedWeaponPose = false;
        }
        if (_preview.Has<SwimPoseStateComponent>())
        {
            ref var sw = ref _preview.Get<SwimPoseStateComponent>();
            sw.PreviewOverride = false;
            sw.Weight = Vector2.Zero;
            sw.Stroking = Vector2.Zero;
            sw.Aside = Vector2.Zero;
            sw.Down = Vector2.Zero;
            sw.Flailing = Vector2.Zero;
            sw.Submerged = 0f;
        }
        if (_preview.Has<ScrambleStateComponent>())
        {
            ref var sc = ref _preview.Get<ScrambleStateComponent>();
            sc.Posture = TrussPosture.ExteriorClimb;
            sc.SlipState = ClimbSlipState.Stable;
            sc.ExternalForceChar = Vector3.Zero;
            sc.LoadRatio = 0f;
        }
        mv.Grounded = true;
        mv.Crouch = 0f;
        mv.CrouchVelocity = 0f;
        mv.Velocity = Vector3.Zero;
        _simVel = Vector3.Zero;
        _jumpSimY = 0f;
        _jumpSimVUp = 0f;
        _jumpHighDropLaunched = false;
    }

    private void StepPreviewSimulation(float dt)
    {
        // Keep preview centered horizontally at stage origin facing +Z, elevating along Y during jump previews!
        ref var tr = ref _preview.Get<TransformComponent>();
        tr.Position = _view.Origin + new Vector3D<double>(0.0, _jumpSimY, 0.0);
        tr.Rotation = Quaternion.Identity;
        tr.WorldMatrix = tr.LocalMatrix;

        ref var mv = ref _preview.Get<CombatMovementComponent>();
        ref readonly var cfg = ref _preview.Get<ProceduralMotionConfigComponent>();
        if (_mode is not (PreviewMode.JumpVertical or PreviewMode.JumpRunning or PreviewMode.JumpHighDrop))
        {
            mv.Grounded = true;
            _jumpSimY = 0f;
            _jumpSimVUp = 0f;
        }
        mv.GroundNormal = Vector3.UnitY;
        mv.Weight = 1f;
        mv.Yaw = 0f;

        if (dt <= 0f) return;

        _modeTimer += dt;
        float headingRad = _headingDeg * (MathF.PI / 180f);
        Vector3 desiredRollDir = new(MathF.Sin(headingRad), 0f, MathF.Cos(headingRad));
        float targetSpeed = 0f;
        float targetCrouch = 0f;
        bool wantCrawl = false, wantSupine = false;

        switch (_mode)
        {
            case PreviewMode.Idle:
                targetSpeed = 0f;
                break;
            case PreviewMode.Walk:
                targetSpeed = mv.WalkSpeed;
                break;
            case PreviewMode.Jog:
                targetSpeed = (mv.WalkSpeed + mv.RunSpeed) * 0.5f;
                break;
            case PreviewMode.Run:
                targetSpeed = mv.RunSpeed;
                break;
            case PreviewMode.Crouch:
                targetSpeed = 0f;
                targetCrouch = 1f;
                break;
            case PreviewMode.CrouchWalk:
                targetSpeed = mv.WalkSpeed * 0.52f;
                targetCrouch = 1f;
                break;
            case PreviewMode.CrouchRun:
                targetSpeed = cfg.CrouchRunSpeed > 1f ? cfg.CrouchRunSpeed : 3.85f;
                targetCrouch = 1f;
                break;
            case PreviewMode.WeaponAds:
            case PreviewMode.WeaponLowReady:
            case PreviewMode.WeaponHighReady:
            case PreviewMode.WeaponHipfire:
            case PreviewMode.WeaponRelaxedCarry:
            case PreviewMode.WeaponPatrolSling:
            case PreviewMode.WeaponBackSling:
            case PreviewMode.WeaponShoulderSling:
            case PreviewMode.WeaponDonSling:
            case PreviewMode.WeaponSwimToBack:
                StepWeaponHandlingPreviewMode(ref mv, dt);
                return;
            case PreviewMode.SwordNamelessGuard:
            case PreviewMode.SwordWestVomTag:
            case PreviewMode.SwordWestOchs:
            case PreviewMode.SwordWestPflug:
            case PreviewMode.SwordWestAlber:
            case PreviewMode.SwordWestHalfSword:
            case PreviewMode.SwordWestZornhau:
            case PreviewMode.SwordWestZwerchhau:
            case PreviewMode.SwordWestMordhau:
            case PreviewMode.SwordEastChudan:
            case PreviewMode.SwordEastJodan:
            case PreviewMode.SwordEastHasso:
            case PreviewMode.SwordEastShomenUchi:
            case PreviewMode.SwordEastKoteUchi:
            case PreviewMode.SwordIaidoNukitsuke:
            case PreviewMode.SwordIaidoNoto:
            case PreviewMode.SwordWestDraw:
            case PreviewMode.SwordWestStow:
            case PreviewMode.UnarmedNamelessGuard:
            case PreviewMode.UnarmedBoxingGuard:
            case PreviewMode.UnarmedBoxingCross:
            case PreviewMode.UnarmedMuayThaiRoundhouse:
            case PreviewMode.UnarmedMuayThaiTeep:
            case PreviewMode.UnarmedSpinningBackKick:
            case PreviewMode.ClinchUnderhook:
            case PreviewMode.ClinchHipThrowOGoshi:
            case PreviewMode.ClinchSeoiNage:
            case PreviewMode.ClinchOsotoGari:
            case PreviewMode.ClinchFootSweep:
            case PreviewMode.ClinchDoubleLeg:
            case PreviewMode.ClinchThaiKnee:
                StepCombatPreviewMode(ref mv, dt);
                break;
            case PreviewMode.AirFrontFlip:
            case PreviewMode.AirBackFlip:
            case PreviewMode.AirSideFlip:
            case PreviewMode.AirFreefallArch:
            case PreviewMode.AirPreImpactBrace:
            case PreviewMode.ZeroGFloat:
            case PreviewMode.FallFlail:
            case PreviewMode.FallHeadShield:
            case PreviewMode.FallUkemiBrace:
                StepAirPreviewMode(ref mv, dt);
                break;
            case PreviewMode.SwimBreaststroke:
            case PreviewMode.SwimSidestroke:
            case PreviewMode.SwimTread:
            case PreviewMode.SwimUnderwater:
            case PreviewMode.SwimFlail:
                StepSwimPreviewMode(ref mv, dt);
                break;
            case PreviewMode.LedgeClamber:
            case PreviewMode.LedgeHang:
            case PreviewMode.ExteriorClimb:
                StepClamberPreviewMode(ref mv, dt);
                break;
            case PreviewMode.CrawlMgsvAds:
            case PreviewMode.CrawlBarrelRoll:
                StepMgsvCrawlPreviewMode(ref mv, dt);
                break;
            case PreviewMode.PoleSwingLache:
            case PreviewMode.PoleCornerWhip:
            case PreviewMode.PoleClimb:
                StepPolePreviewMode(ref mv, dt);
                break;
            case PreviewMode.TrussInteriorCrawl:
            case PreviewMode.UnderBeamSloth:
            case PreviewMode.ExternalForceCling:
            case PreviewMode.SlipFlailCatch:
                StepTrussAndFlailPreviewMode(ref mv, dt);
                break;
            case PreviewMode.VaultSpeed:
            case PreviewMode.VaultKong:
            case PreviewMode.VaultLazy:
            case PreviewMode.VaultDash:
            case PreviewMode.VaultSafety:
                StepVaultPreviewMode(ref mv, in cfg, dt);
                break;
            case PreviewMode.WallRunHoriz:
            case PreviewMode.WallScramble:
            case PreviewMode.WallTicTac:
                StepWallParkourPreviewMode(ref mv, in cfg, dt);
                break;
            case PreviewMode.JumpVertical:
            case PreviewMode.JumpRunning:
            case PreviewMode.JumpHighDrop:
                StepJumpPreviewMode(ref mv, in cfg, dt);
                tr.Position = _view.Origin + new Vector3D<double>(0.0, _jumpSimY, 0.0);
                tr.WorldMatrix = tr.LocalMatrix;
                break;
            case PreviewMode.BrakeStop:
            case PreviewMode.Pivot180:
            case PreviewMode.CrouchSlide:
            case PreviewMode.DolphinDive:
                StepMgsvPreviewMode(ref mv, in cfg, dt);
                break;
            case PreviewMode.FrontCrawl:
                targetSpeed = 1.08f;
                mv.SlowWalkActive = false;
                wantCrawl = true;
                break;
            case PreviewMode.WalkCrawl:
                targetSpeed = 0.62f;
                mv.SlowWalkActive = true;
                wantCrawl = true;
                break;
            case PreviewMode.BackCrawl:
                targetSpeed = 0.85f;
                wantCrawl = true;
                wantSupine = true;
                break;
            case PreviewMode.ProneIdle:
                targetSpeed = 0f;
                wantCrawl = true;
                mv.ProneSettleBlend = 1f;
                break;
            case PreviewMode.SupineIdle:
                targetSpeed = 0f;
                wantCrawl = true;
                wantSupine = true;
                break;
            case PreviewMode.Handstand:
                if (mv.Handstand == HandstandPhase.None && _modeTimer > 0.25f)
                {
                    mv.Handstand = HandstandPhase.ArchPlant;
                    mv.HandstandTime = 0f;
                    mv.HandstandTilt = Vector2.Zero;
                    mv.HandstandTiltVel = Vector2.Zero;
                }
                if (mv.Handstand != HandstandPhase.None)
                {
                    CombatMovementSystem.StepHandstandPhysics(ref mv, default, dt, ref _simVel);
                    if (mv.Handstand == HandstandPhase.Balancing && mv.HandstandTime > 3.5f)
                    {
                        mv.Handstand = HandstandPhase.Exit;
                        mv.HandstandTime = 0f;
                    }
                }
                break;

            case PreviewMode.DiveLeapRoll:
            case PreviewMode.InvertedHandPush:
            case PreviewMode.Roll360Sweep:
                mv.PostureTransition = PostureTransition.None;
                StepRollPreviewMode(ref mv, in cfg, desiredRollDir, dt);
                break;

            case PreviewMode.ProneToStand:
            case PreviewMode.StandToProne:
            case PreviewMode.SupineToStand:
            case PreviewMode.StandToSupine:
            case PreviewMode.ProneSupineFlip:
                StepRightingPreviewMode(ref mv, in cfg, dt);
                break;
        }

        if (_mode is not (PreviewMode.DiveLeapRoll or PreviewMode.InvertedHandPush or PreviewMode.Roll360Sweep or PreviewMode.Handstand
            or PreviewMode.ProneToStand or PreviewMode.StandToProne or PreviewMode.SupineToStand or PreviewMode.StandToSupine or PreviewMode.ProneSupineFlip
            or PreviewMode.BrakeStop or PreviewMode.Pivot180 or PreviewMode.CrouchSlide or PreviewMode.DolphinDive
            or PreviewMode.JumpVertical or PreviewMode.JumpRunning or PreviewMode.JumpHighDrop
            or PreviewMode.VaultSpeed or PreviewMode.VaultKong or PreviewMode.VaultLazy or PreviewMode.VaultDash or PreviewMode.VaultSafety
            or PreviewMode.WallRunHoriz or PreviewMode.WallScramble or PreviewMode.WallTicTac
            or PreviewMode.PoleSwingLache or PreviewMode.PoleCornerWhip or PreviewMode.PoleClimb
            or PreviewMode.TrussInteriorCrawl or PreviewMode.UnderBeamSloth or PreviewMode.ExternalForceCling or PreviewMode.SlipFlailCatch
            or PreviewMode.LedgeClamber or PreviewMode.LedgeHang or PreviewMode.ExteriorClimb
            or PreviewMode.CrawlMgsvAds or PreviewMode.CrawlBarrelRoll
            or PreviewMode.SwimBreaststroke or PreviewMode.SwimSidestroke or PreviewMode.SwimTread or PreviewMode.SwimUnderwater or PreviewMode.SwimFlail
            or PreviewMode.AirFrontFlip or PreviewMode.AirBackFlip or PreviewMode.AirSideFlip
            or PreviewMode.AirFreefallArch or PreviewMode.AirPreImpactBrace or PreviewMode.ZeroGFloat
            or PreviewMode.FallFlail or PreviewMode.FallHeadShield or PreviewMode.FallUkemiBrace
            or PreviewMode.SwordNamelessGuard or PreviewMode.SwordWestVomTag or PreviewMode.SwordWestOchs or PreviewMode.SwordWestPflug or PreviewMode.SwordWestAlber or PreviewMode.SwordWestHalfSword or PreviewMode.SwordWestZornhau or PreviewMode.SwordWestZwerchhau or PreviewMode.SwordWestMordhau
            or PreviewMode.SwordEastChudan or PreviewMode.SwordEastJodan or PreviewMode.SwordEastHasso or PreviewMode.SwordEastShomenUchi or PreviewMode.SwordEastKoteUchi or PreviewMode.SwordIaidoNukitsuke or PreviewMode.SwordIaidoNoto or PreviewMode.SwordWestDraw or PreviewMode.SwordWestStow
            or PreviewMode.UnarmedNamelessGuard or PreviewMode.UnarmedBoxingGuard or PreviewMode.UnarmedBoxingCross or PreviewMode.UnarmedMuayThaiRoundhouse or PreviewMode.UnarmedMuayThaiTeep or PreviewMode.UnarmedSpinningBackKick
            or PreviewMode.ClinchUnderhook or PreviewMode.ClinchHipThrowOGoshi or PreviewMode.ClinchSeoiNage or PreviewMode.ClinchOsotoGari or PreviewMode.ClinchFootSweep or PreviewMode.ClinchDoubleLeg or PreviewMode.ClinchThaiKnee))
        {
            if (_preview.Has<CombatStyleComponent>())
                _preview.Get<CombatStyleComponent>().PreviewOverride = false;
            SyncPreviewSword(false);
            _procedural.PreviewAirGroundDist.Remove(_preview);
            _procedural.PreviewFallRecovery.Remove(_preview);
            _procedural.ResetAirPreviewBlend(_preview);
            _scabbards.ResetWearer(_preview);
            if (_preview.Has<SwimPoseStateComponent>())
            {
                ref var sw = ref _preview.Get<SwimPoseStateComponent>();
                sw.PreviewOverride = false;
                sw.Weight = Vector2.Zero;
            }
            mv.Maneuver = Maneuver.None;
            mv.RollStyle = RollStyle.None;
            mv.Handstand = HandstandPhase.None;
            mv.PostureTransition = PostureTransition.None;
            mv.LocoAction = LocomotionAction.None;
            mv.JumpPhase = JumpPhase.None;
            mv.JumpPhaseTime = 0f;
            mv.VaultKind = VaultKind.None;
            mv.VaultTime = 0f;
            mv.PoleKind = PoleActionKind.None;
            mv.TicTacTimer = 0f;
            mv.CrawlAiming = false;
            mv.CrawlBarrelRolling = false;
            float smooth = 1f - MathF.Exp(-8f * dt);
            _simVel = Vector3.Lerp(_simVel, Vector3.UnitZ * targetSpeed, smooth);
            mv.Velocity = _simVel;
            mv.Intent.Duck = targetCrouch > 0.5f;
            mv.Crouch += (targetCrouch - mv.Crouch) * smooth;
            mv.CrawlHeld = wantCrawl;
            mv.CrawlSupine = wantSupine;
            mv.CrawlWeight += ((wantCrawl ? 1f : 0f) - mv.CrawlWeight) * smooth;
            mv.CrawlSupineBlend += ((wantSupine ? 1f : 0f) - mv.CrawlSupineBlend) * smooth;
            mv.Mode = wantCrawl ? MovementMode.Crawl : MovementMode.Free;
        }

        // Feed live virtual treadmill velocity into ProceduralLocomotionComponent!
        if (_preview.Has<ProceduralLocomotionComponent>())
        {
            ref var loco = ref _preview.Get<ProceduralLocomotionComponent>();
            Vector3 horizVel = new(_simVel.X, 0f, _simVel.Z);
            float hSpd = horizVel.Length();
            bool feetWalking = mv.Handstand == HandstandPhase.None && mv.PostureTransition == PostureTransition.None
                && mv.LocoAction == LocomotionAction.None && mv.JumpPhase == JumpPhase.None
                && mv.Mode is not (MovementMode.Vault or MovementMode.WallRun or MovementMode.PoleSwing or MovementMode.Scramble or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb or MovementMode.Swim or MovementMode.Float or MovementMode.Airborne) && mv.TicTacTimer <= 0f
                && (mv.Maneuver == Maneuver.None || (mv.Maneuver == Maneuver.Roll && mv.RollStyle == RollStyle.WalkDrive));
            loco.MoveSpeed = feetWalking ? hSpd : 0f;
            loco.PendingTravel += feetWalking ? hSpd * dt : 0f;
            loco.TravelFed = true;
            loco.MoveDirection = hSpd > 0.05f ? horizVel / hSpd : Vector3.UnitZ;
            loco.Sneak = Math.Clamp(mv.Crouch, 0f, 1f);
            loco.Reverse = false;
            _treadmillScroll = (_treadmillScroll + hSpd * dt) % 1.0f;
        }
    }

    private static bool IsWeaponHandlingPreviewMode(PreviewMode mode) => mode is
        PreviewMode.WeaponAds or PreviewMode.WeaponLowReady or PreviewMode.WeaponHighReady or PreviewMode.WeaponHipfire
        or PreviewMode.WeaponRelaxedCarry or PreviewMode.WeaponPatrolSling or PreviewMode.WeaponBackSling
        or PreviewMode.WeaponShoulderSling or PreviewMode.WeaponDonSling or PreviewMode.WeaponSwimToBack;

    private static bool IsSlingPreviewMode(PreviewMode mode) => mode is
        PreviewMode.WeaponPatrolSling or PreviewMode.WeaponBackSling or PreviewMode.WeaponShoulderSling
        or PreviewMode.WeaponDonSling or PreviewMode.WeaponSwimToBack;

    private static void ConfigureWeaponHandlingPreview(ref WeaponHandlingComponent wh, PreviewMode mode, float phase)
    {
        wh.PreviewOverride = true;
        wh.PreviewWeaponId = "M16";
        wh.HasSling = IsSlingPreviewMode(mode);
        wh.ActionPhase = Math.Clamp(phase, 0f, 1f);
        wh.ActiveAction = WeaponHandlingAction.None;
        switch (mode)
        {
            case PreviewMode.WeaponAds: wh.CarryPosture = WeaponCarryPosture.Ads; break;
            case PreviewMode.WeaponLowReady: wh.CarryPosture = WeaponCarryPosture.LowReady; break;
            case PreviewMode.WeaponHighReady: wh.CarryPosture = WeaponCarryPosture.HighReady; break;
            case PreviewMode.WeaponHipfire: wh.CarryPosture = WeaponCarryPosture.Hipfire; break;
            case PreviewMode.WeaponRelaxedCarry: wh.CarryPosture = WeaponCarryPosture.RelaxedCarry; break;
            case PreviewMode.WeaponPatrolSling: wh.CarryPosture = WeaponCarryPosture.PatrolSlingHang; break;
            case PreviewMode.WeaponBackSling: wh.CarryPosture = WeaponCarryPosture.BackSlingCarry; break;
            case PreviewMode.WeaponShoulderSling: wh.CarryPosture = WeaponCarryPosture.ShoulderSlingCarry; break;
            case PreviewMode.WeaponDonSling:
                wh.CarryPosture = WeaponCarryPosture.PatrolSlingHang;
                wh.ActiveAction = WeaponHandlingAction.DonSlingLoopThrow;
                break;
            case PreviewMode.WeaponSwimToBack:
                wh.CarryPosture = WeaponCarryPosture.BackSlingCarry;
                wh.ActiveAction = WeaponHandlingAction.SwimToBackSling;
                break;
        }
    }

    private void SyncPreviewRifle(bool wantRifle, bool wantSling)
    {
        if (!SkeletonHierarchy.IsAlive(_preview))
        {
            if (SkeletonHierarchy.IsAlive(_previewRifleSling)) DespawnEntity(_previewRifleSling);
            _previewRifleSling = Entity.Null;
            if (SkeletonHierarchy.IsAlive(_previewRifle)) DespawnEntity(_previewRifle);
            _previewRifle = Entity.Null;
            return;
        }
        if (wantRifle)
        {
            if (!SkeletonHierarchy.IsAlive(_previewRifle) || new WeaponView(_preview).Held != _previewRifle)
            {
                if (!_preview.Has<NaturalWeaponsComponent>()) AddComponent(_preview, new NaturalWeaponsComponent());
                if (HandsSystem.All(_preview).Length == 0) return;
                if (_weaponGrips.Give(_preview, "M16"))
                    _previewRifle = new WeaponView(_preview).Held;
            }
            if (SkeletonHierarchy.IsAlive(_previewRifle))
            {
                if (wantSling)
                {
                    if (!SkeletonHierarchy.IsAlive(_previewRifleSling))
                    {
                        var sling = Proto.SpawnFromPrototype("RifleSling");
                        if (SkeletonHierarchy.IsAlive(sling))
                        {
                            _hierarchy.AttachChild(_previewRifle, sling);
                            _previewRifleSling = sling;
                        }
                    }
                }
                else if (SkeletonHierarchy.IsAlive(_previewRifleSling))
                {
                    _hierarchy.DetachChild(_previewRifle, _previewRifleSling);
                    DespawnEntity(_previewRifleSling);
                    _previewRifleSling = Entity.Null;
                }
            }
        }
        else
        {
            if (SkeletonHierarchy.IsAlive(_previewRifleSling))
            {
                if (SkeletonHierarchy.IsAlive(_previewRifle)) _hierarchy.DetachChild(_previewRifle, _previewRifleSling);
                DespawnEntity(_previewRifleSling);
                _previewRifleSling = Entity.Null;
            }
            if (SkeletonHierarchy.IsAlive(_previewRifle))
            {
                _hands.LetGo(_preview, _previewRifle);
                DespawnEntity(_previewRifle);
                _previewRifle = Entity.Null;
            }
        }
    }

    private void StepWeaponHandlingPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;
        mv.Grounded = true;
        mv.Mode = MovementMode.Free;
        _simVel = Vector3.Zero;
        mv.Velocity = Vector3.Zero;
        _procedural.PreviewAirGroundDist.Remove(_preview);
        _procedural.PreviewFallRecovery.Remove(_preview);
        if (_preview.Has<CombatStyleComponent>())
            _preview.Get<CombatStyleComponent>().PreviewOverride = false;
        if (_preview.Has<SwimPoseStateComponent>())
        {
            ref var sw = ref _preview.Get<SwimPoseStateComponent>();
            sw.PreviewOverride = false;
            sw.Weight = Vector2.Zero;
        }
        SyncPreviewSword(false);
        SyncPreviewRifle(true, IsSlingPreviewMode(_mode));
        if (!_preview.Has<WeaponHandlingComponent>())
            AddComponent(_preview, WeaponHandlingComponent.Default);
        ref var wh = ref _preview.Get<WeaponHandlingComponent>();
        float phase = _forcedPhase >= 0f ? _forcedPhase : ((_modeTimer % 2.4f) / 2.1f);
        ConfigureWeaponHandlingPreview(ref wh, _mode, Math.Clamp(phase, 0f, 1f));
    }

    private static bool IsCombatPreviewMode(PreviewMode mode) => mode is
        PreviewMode.SwordNamelessGuard or PreviewMode.SwordWestVomTag or PreviewMode.SwordWestOchs or PreviewMode.SwordWestPflug or PreviewMode.SwordWestAlber or PreviewMode.SwordWestHalfSword or PreviewMode.SwordWestZornhau or PreviewMode.SwordWestZwerchhau or PreviewMode.SwordWestMordhau
        or PreviewMode.SwordEastChudan or PreviewMode.SwordEastJodan or PreviewMode.SwordEastHasso or PreviewMode.SwordEastShomenUchi or PreviewMode.SwordEastKoteUchi or PreviewMode.SwordIaidoNukitsuke or PreviewMode.SwordIaidoNoto or PreviewMode.SwordWestDraw or PreviewMode.SwordWestStow
        or PreviewMode.UnarmedNamelessGuard or PreviewMode.UnarmedBoxingGuard or PreviewMode.UnarmedBoxingCross or PreviewMode.UnarmedMuayThaiRoundhouse or PreviewMode.UnarmedMuayThaiTeep or PreviewMode.UnarmedSpinningBackKick
        or PreviewMode.ClinchUnderhook or PreviewMode.ClinchHipThrowOGoshi or PreviewMode.ClinchSeoiNage or PreviewMode.ClinchOsotoGari or PreviewMode.ClinchFootSweep or PreviewMode.ClinchDoubleLeg or PreviewMode.ClinchThaiKnee;

    private static bool IsSwordPreviewMode(PreviewMode mode) => mode is
        PreviewMode.SwordNamelessGuard or PreviewMode.SwordWestVomTag or PreviewMode.SwordWestOchs or PreviewMode.SwordWestPflug or PreviewMode.SwordWestAlber or PreviewMode.SwordWestHalfSword or PreviewMode.SwordWestZornhau or PreviewMode.SwordWestZwerchhau or PreviewMode.SwordWestMordhau
        or PreviewMode.SwordEastChudan or PreviewMode.SwordEastJodan or PreviewMode.SwordEastHasso or PreviewMode.SwordEastShomenUchi or PreviewMode.SwordEastKoteUchi or PreviewMode.SwordIaidoNukitsuke or PreviewMode.SwordIaidoNoto or PreviewMode.SwordWestDraw or PreviewMode.SwordWestStow;

    private void SyncPreviewSword(bool wantSword)
    {
        if (!SkeletonHierarchy.IsAlive(_preview))
        {
            if (_previewSwordSpawned && SkeletonHierarchy.IsAlive(_previewSword)) DespawnEntity(_previewSword);
            _previewSword = Entity.Null;
            _previewSwordHolster = null;
            _previewSwordSpawned = false;
            return;
        }
        if (wantSword)
        {
            if (SkeletonHierarchy.IsAlive(_previewSword) && new WeaponView(_preview).Held == _previewSword) return;
            if (!_preview.Has<NaturalWeaponsComponent>()) AddComponent(_preview, new NaturalWeaponsComponent());
            if (HandsSystem.All(_preview).Length == 0) return;

            // Prefer drawing the ACTUAL sword sitting in the preview's belt scabbard so the scabbard becomes visibly EMPTY!
            if (_preview.Has<HolsterComponent>() && _preview.Get<HolsterComponent>().Slots is { } slots)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    var item = slots[i].Storage.Item;
                    if (!SkeletonHierarchy.IsAlive(item) || !item.Has<WeaponItemComponent>()) continue;
                    if (!string.Equals(item.Get<WeaponItemComponent>().Weapon, "Sword", StringComparison.OrdinalIgnoreCase)) continue;
                    slots[i].Storage.Item = Entity.Null;
                    if (_hands.Grip(_preview, item, HandsSystem.SelectFree(_preview, item)))
                    {
                        _previewSword = item;
                        _previewSwordHolster = slots[i];
                        _previewSwordSpawned = false;
                        return;
                    }
                    slots[i].Storage.Item = item;
                }
            }
            if (_weaponGrips.Give(_preview, "Sword"))
            {
                _previewSword = new WeaponView(_preview).Held;
                _previewSwordHolster = null;
                _previewSwordSpawned = true;
            }
        }
        else
        {
            if (SkeletonHierarchy.IsAlive(_previewSword))
            {
                _hands.LetGo(_preview, _previewSword);
                if (_previewSwordHolster != null && !_previewSwordSpawned)
                    _previewSwordHolster.Storage.Item = _previewSword; // Stow cleanly back inside the dynamic scabbard!
                else if (_previewSwordSpawned)
                    DespawnEntity(_previewSword);
            }
            _previewSword = Entity.Null;
            _previewSwordHolster = null;
            _previewSwordSpawned = false;
        }
    }

    private static void ConfigureCombatPreviewStyle(ref CombatStyleComponent cs, PreviewMode mode, float phase)
    {
        cs.PreviewOverride = true;
        cs.PreviewArmed = IsSwordPreviewMode(mode);
        cs.StanceWeight = 1f;
        cs.TechniquePhase = Math.Clamp(phase, 0f, 1f);
        switch (mode)
        {
            case PreviewMode.SwordNamelessGuard:
                cs.SwordStyle = SwordSchool.Nameless; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.NamelessArmed; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestVomTag:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.VomTag; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestOchs:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Ochs; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestPflug:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Pflug; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestAlber:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Alber; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestHalfSword:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.HalfSword;
                cs.ActiveGuard = CombatGuardKind.HalfSwordGuard; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordWestZornhau:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.VomTag; cs.ActiveTechnique = CombatTechniqueKind.Zornhau; break;
            case PreviewMode.SwordWestZwerchhau:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Ochs; cs.ActiveTechnique = CombatTechniqueKind.Zwerchhau; break;
            case PreviewMode.SwordWestMordhau:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.HalfSword;
                cs.ActiveGuard = CombatGuardKind.HalfSwordGuard; cs.ActiveTechnique = CombatTechniqueKind.Mordhau; break;
            case PreviewMode.SwordEastChudan:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Chudan; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordEastJodan:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Jodan; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordEastHasso:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Hasso; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.SwordEastShomenUchi:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Chudan; cs.ActiveTechnique = CombatTechniqueKind.ShomenUchi; break;
            case PreviewMode.SwordEastKoteUchi:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.TwoHanded;
                cs.ActiveGuard = CombatGuardKind.Chudan; cs.ActiveTechnique = CombatTechniqueKind.KoteUchi; break;
            case PreviewMode.SwordIaidoNukitsuke:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.OneHanded; cs.DrawStyle = WeaponDrawStyle.IaidoNukitsuke;
                cs.ActiveGuard = CombatGuardKind.Chudan; cs.ActiveTechnique = CombatTechniqueKind.Nukitsuke; break;
            case PreviewMode.SwordIaidoNoto:
                cs.SwordStyle = SwordSchool.EasternKenjutsu; cs.GripStyle = WeaponGripStyle.OneHanded; cs.DrawStyle = WeaponDrawStyle.IaidoNukitsuke;
                cs.ActiveGuard = CombatGuardKind.Chudan; cs.ActiveTechnique = CombatTechniqueKind.StowWeapon; break;
            case PreviewMode.SwordWestDraw:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded; cs.DrawStyle = WeaponDrawStyle.WesternCrossDraw;
                cs.ActiveGuard = CombatGuardKind.Pflug; cs.ActiveTechnique = CombatTechniqueKind.DrawWeapon; break;
            case PreviewMode.SwordWestStow:
                cs.SwordStyle = SwordSchool.WesternLongsword; cs.GripStyle = WeaponGripStyle.TwoHanded; cs.DrawStyle = WeaponDrawStyle.WesternCrossDraw;
                cs.ActiveGuard = CombatGuardKind.Pflug; cs.ActiveTechnique = CombatTechniqueKind.StowWeapon; break;
            case PreviewMode.UnarmedNamelessGuard:
                cs.UnarmedStyle = UnarmedSchool.Nameless;
                cs.ActiveGuard = CombatGuardKind.NamelessUnarmed; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.UnarmedBoxingGuard:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.BoxingHighGuard; cs.ActiveTechnique = CombatTechniqueKind.None; break;
            case PreviewMode.UnarmedBoxingCross:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.BoxingHighGuard; cs.ActiveTechnique = CombatTechniqueKind.Cross; break;
            case PreviewMode.UnarmedMuayThaiRoundhouse:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.MuayThaiLongGuard; cs.ActiveTechnique = CombatTechniqueKind.RoundhouseKick; break;
            case PreviewMode.UnarmedMuayThaiTeep:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.MuayThaiLongGuard; cs.ActiveTechnique = CombatTechniqueKind.TeepPushKick; break;
            case PreviewMode.UnarmedSpinningBackKick:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.MuayThaiLongGuard; cs.ActiveTechnique = CombatTechniqueKind.SpinningBackKick; break;
            case PreviewMode.ClinchUnderhook:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.UnderhookClinch; break;
            case PreviewMode.ClinchHipThrowOGoshi:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.HipThrowOGoshi; break;
            case PreviewMode.ClinchSeoiNage:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.ShoulderThrowSeoiNage; break;
            case PreviewMode.ClinchOsotoGari:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.OsotoGari; break;
            case PreviewMode.ClinchFootSweep:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.FootSweepDeAshi; break;
            case PreviewMode.ClinchDoubleLeg:
                cs.UnarmedStyle = UnarmedSchool.JudoRingen;
                cs.ActiveGuard = CombatGuardKind.WrestlingStance; cs.ActiveTechnique = CombatTechniqueKind.DoubleLegTakedown; break;
            case PreviewMode.ClinchThaiKnee:
                cs.UnarmedStyle = UnarmedSchool.BoxingMuayThai;
                cs.ActiveGuard = CombatGuardKind.MuayThaiLongGuard; cs.ActiveTechnique = CombatTechniqueKind.ClinchKnee; break;
        }
    }

    private void StepCombatPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;
        mv.Grounded = true;
        mv.Mode = MovementMode.Free;
        _simVel = Vector3.Zero;
        mv.Velocity = Vector3.Zero;
        _procedural.PreviewAirGroundDist.Remove(_preview);
        _procedural.PreviewFallRecovery.Remove(_preview);
        if (_preview.Has<SwimPoseStateComponent>())
        {
            ref var sw = ref _preview.Get<SwimPoseStateComponent>();
            sw.PreviewOverride = false;
            sw.Weight = Vector2.Zero;
        }

        SyncPreviewSword(IsSwordPreviewMode(_mode));
        SyncPreviewRifle(IsWeaponHandlingPreviewMode(_mode), IsSlingPreviewMode(_mode));
        if (_preview.Has<WeaponHandlingComponent>() && !IsWeaponHandlingPreviewMode(_mode))
        {
            ref var wh = ref _preview.Get<WeaponHandlingComponent>();
            wh.PreviewOverride = false;
            wh.CarryPosture = WeaponCarryPosture.None;
            wh.ActiveAction = WeaponHandlingAction.None;
            wh.HasSolvedWeaponPose = false;
        }
        if (!_preview.Has<CombatStyleComponent>())
            AddComponent(_preview, new CombatStyleComponent());
        ref var cs = ref _preview.Get<CombatStyleComponent>();
        float phase = _forcedPhase >= 0f ? _forcedPhase : ((_modeTimer % 1.25f) / 1.05f);
        ConfigureCombatPreviewStyle(ref cs, _mode, Math.Clamp(phase, 0f, 1f));
    }

    private void StepAirPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.CrawlAiming = false;
        mv.CrawlBarrelRolling = false;
        mv.Crouch = 0f;
        mv.Grounded = false;
        if (_preview.Has<SwimPoseStateComponent>())
        {
            ref var sw = ref _preview.Get<SwimPoseStateComponent>();
            sw.PreviewOverride = false;
            sw.Weight = Vector2.Zero;
        }
        _procedural.PreviewAirGroundDist.Remove(_preview);
        _procedural.PreviewFallRecovery.Remove(_preview);
        if (_preview.Has<CombatStyleComponent>())
        {
            ref var cs = ref _preview.Get<CombatStyleComponent>();
            cs.PreviewOverride = IsCombatPreviewMode(_mode);
            cs.ActiveTechnique = CombatTechniqueKind.None;
            cs.TechniquePhase = 0f;
            cs.ClinchMove = CombatTechniqueKind.None;
        }
        SyncPreviewSword(IsSwordPreviewMode(_mode));
        SyncPreviewRifle(IsWeaponHandlingPreviewMode(_mode), IsSlingPreviewMode(_mode));
        if (_preview.Has<WeaponHandlingComponent>() && !IsWeaponHandlingPreviewMode(_mode))
        {
            ref var wh = ref _preview.Get<WeaponHandlingComponent>();
            wh.PreviewOverride = false;
            wh.CarryPosture = WeaponCarryPosture.None;
            wh.ActiveAction = WeaponHandlingAction.None;
            wh.HasSolvedWeaponPose = false;
        }

        if (_mode is PreviewMode.AirFrontFlip or PreviewMode.AirBackFlip or PreviewMode.AirSideFlip)
        {
            mv.Mode = MovementMode.Airborne;
            mv.Maneuver = Maneuver.AirFlip;
            mv.FlipFromRoll = false;
            mv.RollHeading = _mode == PreviewMode.AirBackFlip ? MathF.PI : (_mode == PreviewMode.AirSideFlip ? MathF.PI * 0.5f : 0f);
            float phase = _forcedPhase >= 0f ? _forcedPhase : ((_modeTimer % 1.05f) / 0.72f);
            mv.RollPhase = Math.Clamp(phase, 0f, 1f);
            mv.RollAngle = ParametricAirModel.EvaluateFlipSpinAngleRad(mv.RollPhase) * (180f / MathF.PI);
            _simVel = Vector3.Zero;
            mv.Velocity = Vector3.Zero;
        }
        else if (_mode == PreviewMode.ZeroGFloat)
        {
            mv.Mode = MovementMode.Float;
            mv.Maneuver = Maneuver.None;
            _simVel = Vector3.Zero;
            mv.Velocity = Vector3.Zero;
        }
        else if (_mode is PreviewMode.AirFreefallArch or PreviewMode.AirPreImpactBrace)
        {
            mv.Mode = MovementMode.Airborne;
            mv.Maneuver = Maneuver.None;
            _simVel = new Vector3(0f, -15.5f, 0f);
            mv.Velocity = _simVel;
            _procedural.PreviewAirGroundDist[_preview] = _mode == PreviewMode.AirPreImpactBrace ? 1.6f : 50f;
        }
        else
        {
            mv.Mode = MovementMode.Airborne;
            mv.Maneuver = Maneuver.None;
            _simVel = Vector3.Zero;
            mv.Velocity = Vector3.Zero;
            float t = _forcedPhase >= 0f ? _forcedPhase * 1.2f : _modeTimer;
            _procedural.PreviewFallRecovery[_preview] = new ParametricFallRecoveryInput
            {
                Time = t,
                FlailWeight = _mode == PreviewMode.FallFlail ? 1f : 0f,
                ProtectHeadWeight = _mode == PreviewMode.FallHeadShield ? 0.5f : 0f,
                FaceShieldWeight = _mode == PreviewMode.FallHeadShield ? 0.6f : 0f,
                BraceWeight = _mode == PreviewMode.FallUkemiBrace ? 1f : 0f,
                ImpactDirChar = _mode == PreviewMode.FallUkemiBrace && (_forcedPhase > 0.5f || (_forcedPhase < 0f && ((int)(_modeTimer / 1.5f) & 1) == 1))
                    ? -Vector3.UnitZ : Vector3.UnitZ,
            };
        }
    }

    private void StepSwimPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.CrawlAiming = false;
        mv.CrawlBarrelRolling = false;
        mv.Crouch = 0f;
        mv.Grounded = false;
        mv.Mode = MovementMode.Swim;

        if (!_preview.Has<SwimPoseStateComponent>())
            AddComponent(_preview, new SwimPoseStateComponent());
        ref var sw = ref _preview.Get<SwimPoseStateComponent>();
        sw.PreviewOverride = true;
        sw.Weight = new Vector2(1f, 0f);
        sw.Stroking = _mode is PreviewMode.SwimBreaststroke or PreviewMode.SwimSidestroke or PreviewMode.SwimUnderwater ? new Vector2(1f, 0f) : Vector2.Zero;
        sw.Aside = _mode == PreviewMode.SwimSidestroke ? new Vector2(1f, 0f) : Vector2.Zero;
        sw.Submerged = _mode == PreviewMode.SwimUnderwater ? 1f : 0f;
        sw.Down = _mode == PreviewMode.SwimUnderwater ? new Vector2(28f * (MathF.PI / 180f), 0f) : Vector2.Zero;
        sw.Flailing = _mode == PreviewMode.SwimFlail ? new Vector2(1f, 0f) : Vector2.Zero;

        if (_forcedPhase >= 0f)
        {
            sw.Tread = sw.Stroke = sw.Flail = _forcedPhase;
        }
        else
        {
            sw.Tread = ParametricSwimModel.Wrap01(sw.Tread + dt * 0.95f);
            sw.Stroke = ParametricSwimModel.Wrap01(sw.Stroke + dt * (_mode == PreviewMode.SwimSidestroke ? 0.78f : 0.85f));
            sw.Flail = ParametricSwimModel.Wrap01(sw.Flail + dt * 1.85f);
        }

        float spd = _mode switch
        {
            PreviewMode.SwimBreaststroke => 1.5f,
            PreviewMode.SwimSidestroke => 1.2f,
            PreviewMode.SwimUnderwater => 1.4f,
            _ => 0f,
        };
        _simVel = Vector3.UnitZ * spd;
        mv.Velocity = _simVel;
    }

    private void StepClamberPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.CrawlAiming = false;
        mv.CrawlBarrelRolling = false;
        mv.Crouch = 0f;
        mv.Grounded = false;
        mv.LedgeHeight = 1.92f;
        mv.LedgeDistance = 0.34f;
        mv.ClimbDistance = 0.36f;

        if (_mode == PreviewMode.LedgeClamber)
        {
            mv.Mode = MovementMode.LedgeClimb;
            mv.ClimbTime = 1.15f;
            mv.LedgeTime = _forcedActionTime >= 0f ? _forcedActionTime : (_modeTimer % (mv.ClimbTime + 0.45f));
            var lcfg = _preview.Has<LedgeProbeConfigComponent>() ? _preview.Get<LedgeProbeConfigComponent>() : new LedgeProbeConfigComponent();
            float p = mv.ClimbProgress;
            static float S(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }
            mv.ClimbRise = mv.LedgeHeight * S(p / MathF.Max(0.05f, lcfg.RiseEnd));
            mv.ClimbForward = (mv.LedgeDistance + 0.35f + lcfg.OverClearance) * S((p - lcfg.OverStart) / MathF.Max(0.05f, 1f - lcfg.OverStart));
            mv.Tilt = Vector2.Zero;
            _simVel = Vector3.Zero;
        }
        else if (_mode == PreviewMode.LedgeHang)
        {
            mv.Mode = MovementMode.LedgeHang;
            mv.ShimmyVelocity = MathF.Sin(_modeTimer * 1.4f) * 1.1f;
            mv.LedgeTravel += mv.ShimmyVelocity * dt;
            mv.Tilt = new Vector2(MathF.Sin(_modeTimer * 2.2f) * 0.25f, MathF.Cos(_modeTimer * 3.1f) * 0.22f);
            _simVel = Vector3.UnitX * mv.ShimmyVelocity;
        }
        else
        {
            mv.Mode = MovementMode.Climb;
            mv.ClimbTravel += new Vector2(0f, 1.35f * dt);
            mv.Tilt = new Vector2(MathF.Sin(_modeTimer * 2.8f) * 0.14f, 0.12f);
            _simVel = Vector3.UnitY * 1.35f;
        }
        mv.Velocity = _simVel;
    }

    private void StepMgsvCrawlPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.Mode = MovementMode.Crawl;
        mv.CrawlHeld = true;
        mv.CrawlWeight = 1f;
        mv.Grounded = true;
        mv.Crouch = 0f;
        _simVel = Vector3.Zero;
        mv.Velocity = Vector3.Zero;

        if (_mode == PreviewMode.CrawlMgsvAds)
        {
            // Continuously sweeps aim yaw 0° -> 90° (50/50 side) -> 180° (Supine) -> -90° -> 0° while legs stay anchored!
            mv.CrawlAiming = true;
            mv.CrawlBarrelRolling = false;
            float sweep = MathF.Sin(_modeTimer * 0.85f) * MathF.PI;
            mv.CrawlAimYawRad = sweep;
            float absDeg = MathF.Abs(sweep) * (180f / MathF.PI);
            float tSup = Math.Clamp((absDeg - 40f) / 95f, 0f, 1f);
            mv.CrawlSupineBlend = tSup * tSup * (3f - 2f * tSup);
            mv.CrawlSupine = mv.CrawlSupineBlend >= 0.5f;
        }
        else
        {
            // Alternates 180° (Prone -> Supine) and 360° MGSV lateral ground barrel rolls!
            const float rollDur = 0.58f;
            const float holdDur = 0.45f;
            float cycle = rollDur + holdDur;
            float t = _modeTimer % cycle;
            int idx = (int)(_modeTimer / cycle);
            mv.CrawlAiming = false;
            if (t < rollDur)
            {
                mv.CrawlBarrelRolling = true;
                mv.CrawlBarrelRollTime = t;
                mv.CrawlBarrelRollDuration = rollDur;
                mv.CrawlBarrelRollDir = (idx & 1) == 0 ? 1f : -1f;
                mv.CrawlBarrelStartSupine = (idx & 1) == 0 ? 0f : 1f;
                mv.CrawlBarrelEndSupine = (idx & 1) == 0 ? 1f : 0f;
                mv.CrawlSupineBlend = float.Lerp(mv.CrawlBarrelStartSupine, mv.CrawlBarrelEndSupine, t / rollDur);
            }
            else
            {
                mv.CrawlBarrelRolling = false;
                mv.CrawlSupineBlend = (idx & 1) == 0 ? 1f : 0f;
                mv.CrawlSupine = mv.CrawlSupineBlend >= 0.5f;
            }
        }
    }

    private void StepPolePreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;
        mv.Grounded = false;
        mv.Mode = MovementMode.PoleSwing;

        if (_mode == PreviewMode.PoleSwingLache)
        {
            mv.PoleKind = PoleActionKind.HorizontalSwing;
            float w = 2.95f;
            mv.PoleAngle = MathF.Sin(_modeTimer * w) * 1.08f;
            mv.PoleAngularVel = MathF.Cos(_modeTimer * w) * (1.08f * w);
            _simVel = Vector3.UnitZ * (mv.PoleAngularVel * 1.05f);
        }
        else if (_mode == PreviewMode.PoleCornerWhip)
        {
            mv.PoleKind = PoleActionKind.VerticalCornerWhip;
            mv.PoleSide = 1f;
            mv.PoleAngularVel = 8.4f;
            _simVel = Vector3.UnitZ * 4.2f;
        }
        else
        {
            mv.PoleKind = PoleActionKind.VerticalPoleClimb;
            mv.PoleClimbTravel += 1.65f * dt;
            _simVel = Vector3.UnitY * 1.65f;
        }
        mv.Velocity = _simVel;
    }

    private void StepTrussAndFlailPreviewMode(ref CombatMovementComponent mv, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.PoleKind = PoleActionKind.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;
        mv.Grounded = false;
        mv.Mode = MovementMode.Scramble;

        if (!_preview.Has<ScrambleStateComponent>()) AddComponent(_preview, new ScrambleStateComponent());
        ref var sc = ref _preview.Get<ScrambleStateComponent>();
        sc.GripStamina = 0.7f;

        if (_mode == PreviewMode.TrussInteriorCrawl)
        {
            sc.Posture = TrussPosture.TrussInteriorCrawl;
            sc.SlipState = ClimbSlipState.Stable;
            sc.LoadRatio = 0.35f;
            sc.ExternalForceChar = -Vector3.UnitY;
            mv.ClimbTravel += new Vector2(0f, 1.05f * dt);
            _simVel = Vector3.UnitZ * 1.05f;
        }
        else if (_mode == PreviewMode.UnderBeamSloth)
        {
            sc.Posture = TrussPosture.UnderBeamSloth;
            sc.SlipState = ClimbSlipState.Stable;
            sc.LoadRatio = 0.40f;
            sc.ExternalForceChar = -Vector3.UnitY;
            mv.ClimbTravel += new Vector2(0f, 0.95f * dt);
            _simVel = Vector3.UnitZ * 0.95f;
        }
        else if (_mode == PreviewMode.ExternalForceCling)
        {
            sc.Posture = TrussPosture.ExteriorClimb;
            sc.SlipState = ClimbSlipState.Stable;
            float gust = 0.5f + 0.5f * MathF.Sin(_modeTimer * 1.6f);
            float pullG = float.Lerp(0.45f, 1.85f, gust);
            sc.LoadRatio = float.Lerp(0.55f, 0.98f, gust);
            sc.ExternalForceChar = new Vector3(0.25f * gust, -1.0f, -pullG);
            _simVel = Vector3.Zero;
        }
        else
        {
            sc.Posture = TrussPosture.ExteriorClimb;
            sc.SlipState = ClimbSlipState.FlailToCatch;
            sc.SlipStateTimer = _modeTimer % 0.62f;
            sc.LoadRatio = 0.92f;
            sc.ExternalForceChar = -Vector3.UnitY;
            sc.FlailReachTargetWorld = _view.Origin + new Vector3D<double>(0.0, 1.88, 0.36);
            _simVel = -Vector3.UnitY * 2.4f;
        }
        mv.Velocity = _simVel;
    }

    private void StepVaultPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.TicTacTimer = 0f;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;

        var kind = _mode switch
        {
            PreviewMode.VaultKong => VaultKind.Kong,
            PreviewMode.VaultLazy => VaultKind.Lazy,
            PreviewMode.VaultDash => VaultKind.Dash,
            PreviewMode.VaultSafety => VaultKind.Safety,
            _ => VaultKind.Speed,
        };
        float obsH = kind == VaultKind.Kong ? 0.92f : kind == VaultKind.Safety ? 0.85f : 0.98f;
        float obsD = kind == VaultKind.Kong ? 1.15f : 0.45f;
        float entrySpd = kind == VaultKind.Safety ? 2.6f : MathF.Max(_testSpeed, 4.8f);
        float vaultDur = ParkourScanner.VaultDuration(kind, entrySpd, obsD);
        const float approachDur = 0.65f;
        const float runoutDur = 0.55f;
        float cycle = approachDur + vaultDur + runoutDur;
        float t = _modeTimer % cycle;

        if (t < approachDur)
        {
            mv.Mode = MovementMode.Free;
            mv.VaultKind = VaultKind.None;
            mv.VaultTime = 0f;
            mv.Grounded = true;
            _simVel = Vector3.Lerp(_simVel, Vector3.UnitZ * entrySpd, 1f - MathF.Exp(-10f * dt));
            mv.Velocity = _simVel;
        }
        else if (t < approachDur + vaultDur)
        {
            mv.Mode = MovementMode.Vault;
            mv.VaultKind = kind;
            mv.VaultTime = t - approachDur;
            mv.VaultDuration = vaultDur;
            mv.VaultMirror = 1f;
            mv.VaultObstacleHeight = obsH;
            mv.VaultObstacleDepth = obsD;
            mv.VaultEntrySpeed = entrySpd;
            mv.VaultAnchorWorld = Vector3D<double>.Zero; // Pure char-space preview on treadmill!
            mv.Grounded = false;
            _simVel = Vector3.UnitZ * (entrySpd * cfg.VaultSpeedRetention);
            mv.Velocity = _simVel;
        }
        else
        {
            mv.Mode = MovementMode.Free;
            mv.VaultKind = VaultKind.None;
            mv.VaultTime = 0f;
            mv.Grounded = true;
            _simVel = Vector3.UnitZ * (entrySpd * cfg.VaultSpeedRetention);
            mv.Velocity = _simVel;
        }
    }

    private void StepWallParkourPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.JumpPhase = JumpPhase.None;
        mv.VaultKind = VaultKind.None;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;
        mv.Grounded = false;

        if (_mode == PreviewMode.WallTicTac)
        {
            float kickDur = Math.Clamp(cfg.TicTacDuration > 0.05f ? cfg.TicTacDuration : 0.14f, 0.08f, 0.24f);
            const float runDur = 0.55f;
            const float airDur = 0.45f;
            float cycle = runDur + kickDur + airDur;
            float t = _modeTimer % cycle;
            mv.WallSide = 1f; // Wall on RIGHT (-X)
            mv.WallRunDistance = 0.56f;
            mv.WallHold = 1f;
            mv.WallIsFront = false;

            if (t < runDur)
            {
                mv.Mode = MovementMode.WallRun;
                mv.TicTacTimer = 0f;
                mv.WallRunTravel += 5.2f * dt;
                _simVel = Vector3.UnitZ * 5.2f;
            }
            else if (t < runDur + kickDur)
            {
                mv.Mode = MovementMode.Airborne;
                mv.TicTacDuration = kickDur;
                mv.TicTacTimer = kickDur - (t - runDur);
                _simVel = new Vector3(cfg.TicTacKickOut, cfg.TicTacKickUp, 3.8f);
            }
            else
            {
                mv.Mode = MovementMode.Airborne;
                mv.TicTacTimer = 0f;
                mv.JumpPhase = JumpPhase.Ascent;
                mv.JumpTakeoffSpeed = 4.6f;
                _simVel = new Vector3(3.2f, 2.4f - (t - runDur - kickDur) * 9.81f, 3.8f);
            }
            mv.Velocity = _simVel;
            return;
        }

        mv.Mode = MovementMode.WallRun;
        mv.TicTacTimer = 0f;
        mv.WallRunDistance = 0.56f;
        mv.WallSide = 1f; // Wall on RIGHT (-X) for Horizontal Wall Run
        mv.WallHold = 1f;
        if (_mode == PreviewMode.WallScramble)
        {
            mv.WallIsFront = true;
            mv.WallVertical = 1f;
            float upSpd = 3.8f;
            mv.WallRunTravel += upSpd * dt;
            _simVel = Vector3.UnitY * upSpd;
        }
        else
        {
            mv.WallIsFront = false;
            mv.WallVertical = 0f;
            float runSpd = MathF.Max(_testSpeed, 5.4f);
            mv.WallRunTravel += runSpd * dt;
            _simVel = Vector3.UnitZ * runSpd;
        }
        mv.Velocity = _simVel;
    }

    private void StepJumpPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.LocoAction = LocomotionAction.None;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Crouch = 0f;

        const float gravity = 9.81f;
        float landDur = Math.Clamp(cfg.JumpLandingDuration > 0.05f ? cfg.JumpLandingDuration : 0.22f, 0.10f, 0.50f);
        float baseTakeoff = Math.Clamp(cfg.JumpTakeoffDuration > 0.03f ? cfg.JumpTakeoffDuration : 0.11f, 0.04f, 0.28f);

        if (_mode == PreviewMode.JumpHighDrop)
        {
            if (!_jumpHighDropLaunched && mv.JumpPhase == JumpPhase.None)
            {
                if (_modeTimer >= 0.45f)
                {
                    _jumpHighDropLaunched = true;
                    _jumpSimY = 2.55f;
                    _jumpSimVUp = -3.0f;
                    mv.Grounded = false;
                    mv.JumpPhase = JumpPhase.Descent;
                    mv.JumpPhaseTime = 0f;
                    mv.JumpTakeoffSpeed = 0f;
                    mv.JumpMirror = 1f;
                }
                else
                {
                    mv.Grounded = true;
                    _jumpSimY = 0f;
                    _jumpSimVUp = 0f;
                    _simVel = Vector3.Zero;
                    mv.Velocity = Vector3.Zero;
                    return;
                }
            }
        }
        else if (mv.JumpPhase == JumpPhase.None)
        {
            float approachSpd = _mode == PreviewMode.JumpRunning ? MathF.Max(_testSpeed, 5.2f) : 0f;
            float approachDur = _mode == PreviewMode.JumpRunning ? 0.72f : 0.48f;
            _simVel = Vector3.Lerp(_simVel, Vector3.UnitZ * approachSpd, 1f - MathF.Exp(-10f * dt));
            _simVel.Y = 0f;
            mv.Grounded = true;
            mv.Velocity = _simVel;
            if (_modeTimer >= approachDur)
            {
                float runW = Math.Clamp((approachSpd - 1.4f) / 3.8f, 0f, 1f);
                mv.JumpPhase = JumpPhase.Takeoff;
                mv.JumpPhaseTime = 0f;
                mv.JumpTakeoffDuration = MathF.Max(0.055f, baseTakeoff * float.Lerp(1.0f, 0.62f, runW));
                mv.JumpTakeoffSpeed = approachSpd;
                mv.JumpMirror = _jumpPreviewMirror;
                _jumpPreviewMirror = -_jumpPreviewMirror;
            }
            return;
        }

        if (mv.JumpPhase == JumpPhase.Takeoff)
        {
            mv.JumpPhaseTime += dt;
            mv.Grounded = true;
            _jumpSimY = 0f;
            _jumpSimVUp = 0f;
            _simVel = Vector3.UnitZ * mv.JumpTakeoffSpeed;
            mv.Velocity = _simVel;
            if (mv.JumpPhaseTime >= mv.JumpTakeoffDuration)
            {
                float runW = Math.Clamp((mv.JumpTakeoffSpeed - 1.4f) / 3.8f, 0f, 1f);
                _jumpSimVUp = float.Lerp(5.4f, 4.9f, runW);
                _jumpSimY = 0.002f;
                mv.Grounded = false;
                mv.JumpPhase = JumpPhase.Ascent;
                mv.JumpPhaseTime = 0f;
                _simVel = Vector3.UnitZ * (mv.JumpTakeoffSpeed * (1f + 0.08f * runW)) + Vector3.UnitY * _jumpSimVUp;
                mv.Velocity = _simVel;
            }
            return;
        }

        if (mv.JumpPhase is JumpPhase.Ascent or JumpPhase.Apex or JumpPhase.Descent)
        {
            mv.JumpPhaseTime += dt;
            _jumpSimVUp -= gravity * dt;
            _jumpSimY += _jumpSimVUp * dt;
            mv.Grounded = false;

            if (_jumpSimY <= 0f && _jumpSimVUp < 0f)
            {
                mv.JumpImpactSpeed = MathF.Abs(_jumpSimVUp);
                _jumpSimY = 0f;
                _jumpSimVUp = 0f;
                mv.Grounded = true;
                mv.JumpPhase = JumpPhase.Landing;
                mv.JumpPhaseTime = 0f;
                _simVel.Y = 0f;
                mv.Velocity = _simVel;
                return;
            }

            mv.JumpPhase = _jumpSimVUp > 1.2f ? JumpPhase.Ascent
                : _jumpSimVUp < -1.2f ? JumpPhase.Descent
                : JumpPhase.Apex;
            _simVel.Y = _jumpSimVUp;
            mv.Velocity = _simVel;
            return;
        }

        if (mv.JumpPhase == JumpPhase.Landing)
        {
            mv.JumpPhaseTime += dt;
            mv.Grounded = true;
            _jumpSimY = 0f;
            _jumpSimVUp = 0f;
            float postSpd = _mode == PreviewMode.JumpRunning ? MathF.Max(_testSpeed, 5.2f) : 0f;
            _simVel = Vector3.Lerp(_simVel, Vector3.UnitZ * postSpd, 1f - MathF.Exp(-8f * dt));
            _simVel.Y = 0f;
            mv.Velocity = _simVel;
            if (mv.JumpPhaseTime >= landDur)
            {
                mv.JumpPhase = JumpPhase.None;
                mv.JumpPhaseTime = 0f;
                _modeTimer = 0f;
                _jumpHighDropLaunched = false;
            }
        }
    }

    private void StepMgsvPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        mv.PostureTransition = PostureTransition.None;
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;

        float entrySpd = MathF.Max(_testSpeed, 4.8f);
        var targetAction = _mode switch
        {
            PreviewMode.BrakeStop => LocomotionAction.BrakeStop,
            PreviewMode.Pivot180 => LocomotionAction.Pivot180,
            PreviewMode.CrouchSlide => LocomotionAction.CrouchSlide,
            _ => LocomotionAction.DolphinDive,
        };
        float dur = targetAction switch
        {
            LocomotionAction.DolphinDive => MathF.Max(0.32f, cfg.DolphinDiveDuration),
            LocomotionAction.Pivot180 => 0.42f,
            LocomotionAction.CrouchSlide => 0.40f,
            _ => 0.36f,
        };
        const float approachDur = 0.65f;
        const float recoverDur = 0.55f;
        float cycle = approachDur + dur + recoverDur;
        float t = _modeTimer % cycle;

        if (t < approachDur)
        {
            mv.LocoAction = LocomotionAction.None;
            mv.LocoActionTime = 0f;
            mv.Crouch = 0f;
            _simVel = Vector3.Lerp(_simVel, Vector3.UnitZ * entrySpd, 1f - MathF.Exp(-10f * dt));
            mv.Velocity = _simVel;
        }
        else if (t < approachDur + dur)
        {
            float localT = t - approachDur;
            mv.LocoAction = targetAction;
            mv.LocoActionTime = localT;
            mv.LocoActionDuration = dur;
            mv.LocoActionSpeed = entrySpd;
            mv.LocoActionDir = Vector3.UnitZ;
            mv.LocoPivotTargetDir = -Vector3.UnitZ;
            mv.LocoActionMirror = 1f;
            float ph = Math.Clamp(localT / dur, 0f, 1f);
            float spdNow = targetAction == LocomotionAction.Pivot180
                ? (ph < 0.56f ? entrySpd * (1f - ph / 0.56f) : entrySpd * 0.75f * ((ph - 0.56f) / 0.44f))
                : entrySpd * (1f - ph);
            _simVel = Vector3.UnitZ * spdNow;
            mv.Velocity = _simVel;
        }
        else
        {
            mv.LocoAction = LocomotionAction.None;
            mv.LocoActionTime = 0f;
            if (targetAction == LocomotionAction.DolphinDive)
            {
                mv.CrawlHeld = true;
                mv.CrawlWeight = 1f;
                mv.CrawlSupine = false;
                _simVel = Vector3.Zero;
            }
            else if (targetAction == LocomotionAction.CrouchSlide)
            {
                mv.Crouch = 1f;
                _simVel = Vector3.UnitZ * (cfg.CrouchRunSpeed > 1f ? cfg.CrouchRunSpeed : 3.85f);
            }
            else if (targetAction == LocomotionAction.Pivot180)
            {
                _simVel = Vector3.UnitZ * entrySpd;
            }
            else
            {
                _simVel = Vector3.Zero;
            }
            mv.Velocity = _simVel;
        }
    }

    private void StepRightingPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, float dt)
    {
        mv.Maneuver = Maneuver.None;
        mv.RollStyle = RollStyle.None;
        mv.Handstand = HandstandPhase.None;
        _simVel = Vector3.Zero;
        mv.Velocity = Vector3.Zero;

        var wanted = _mode switch
        {
            PreviewMode.ProneToStand => PostureTransition.ProneToStand,
            PreviewMode.StandToProne => PostureTransition.StandToProne,
            PreviewMode.SupineToStand => PostureTransition.SupineToStand,
            PreviewMode.StandToSupine => PostureTransition.StandToSupine,
            _ => PostureTransition.ProneToSupine,
        };
        float dur = MovementManeuvers.PostureTransitionDuration(wanted, cfg);
        const float holdEnds = 0.40f;
        float cycle = dur + holdEnds * 2f;
        float localT = _modeTimer % cycle;
        mv.PostureTransition = wanted;
        mv.PostureMirror = 1f;
        mv.PostureEndInCrouch = false;
        mv.PosturePhase = Math.Clamp((localT - holdEnds) / dur, 0f, 1f);
    }

    private void StepRollPreviewMode(ref CombatMovementComponent mv, in ProceduralMotionConfigComponent cfg, Vector3 rollDir, float dt)
    {
        mv.CrawlHeld = false;
        mv.CrawlWeight = 0f;
        mv.Handstand = HandstandPhase.None;

        if (mv.Maneuver != Maneuver.Roll)
        {
            // Drive approach at the live TestSpeed so you immediately compare slow (steep UP) vs sprint (long FORWARD)!
            float approachSpd = Math.Clamp(_testSpeed, 1.4f, 10.0f);
            _simVel = Vector3.Lerp(_simVel, rollDir * approachSpd, 1f - MathF.Exp(-10f * dt));
            mv.Velocity = _simVel;
            mv.Crouch = MathF.Max(0f, mv.Crouch - 4f * dt);
            if (_modeTimer >= 0.65f)
            {
                MovementManeuvers.StartRoll(ref mv, rollDir, _simVel.Length(), Vector3.UnitZ, -Vector3.UnitX, fromCrouch: false);
                _modeTimer = 0f;
            }
            return;
        }

        // Drive roll intent for each showcase mode:
        bool holdCtrl = _mode switch
        {
            PreviewMode.Roll360Sweep => true,
            PreviewMode.InvertedHandPush => mv.RollStyle != RollStyle.Tucked || mv.RollAngle < 155f,
            _ => false, // DiveLeapRoll: completes one crisp WalkDrive -> DiveLeap -> HandCatch -> Shoulder Roll -> Stand-up!
        };

        Vector3 wish = rollDir;
        if (_mode == PreviewMode.Roll360Sweep && mv.RollStyle == RollStyle.Tucked)
        {
            // Continuously sweep 0 -> 360 deg so you watch donkey <-> diagonal <-> horizontal arm-wrap <-> backward morph live!
            float sweepRad = (_modeTimer * 0.95f) % MathF.Tau;
            wish = new Vector3(MathF.Sin(sweepRad), 0f, MathF.Cos(sweepRad));
            _headingDeg = LaneMath.WrapAngle(sweepRad) * (180f / MathF.PI);
            float sweepSpd = MathF.Max(_testSpeed, 2.4f);
            if (_simVel.Length() < sweepSpd)
                _simVel = wish * sweepSpd;
        }

        var intent = new MovementIntent { Roll = holdCtrl, Move = new Vector2(wish.X, wish.Z) };
        Vector3 slope = MovementManeuvers.ApplyRollForces(ref mv, intent, Vector3.UnitY, Vector3.UnitY, wish, Vector3.Zero, dt, ref _simVel, cfg);
        MovementManeuvers.AdvanceRollFromVelocity(ref mv, _simVel, slope, Vector3.UnitZ, -Vector3.UnitX, dt, cfg);
        if (mv.RollStyle == RollStyle.HandPushLeap && mv.RollSubPhase < 0.05f && _simVel.LengthSquared() > 1e-4f)
        {
            float spdNow = _simVel.Length();
            float fast01 = Math.Clamp((spdNow - 1.8f) / 4.8f, 0f, 1f);
            float pushBoost = float.Lerp(1.02f, cfg.HandPushForwardBoost, fast01);
            _simVel = Vector3.Normalize(_simVel) * MathF.Max(spdNow * pushBoost, 1.8f);
        }
        mv.Velocity = _simVel;
        MovementManeuvers.StepCrouch(ref mv, default, dt);
    }

    // =========================================================================================================
    // Live 3D Treadmill & Procedural Telemetry Overlay
    // =========================================================================================================

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        var pen = _view.Pen;

        // Scrolling ground treadmill grid at Y = Origin.Y so travel speed, leap distance & floor planting read cleanly!
        var orig = _view.Origin;
        const int half = 4;
        for (int ix = -half; ix <= half; ix++)
        {
            var a = orig + new Vector3D<double>(ix * 0.5, 0.003, -half * 0.5);
            var b = orig + new Vector3D<double>(ix * 0.5, 0.003, half * 0.5);
            pen.Line(a, b, ix == 0 ? GridAxisZ : GridColor, ix == 0 ? 1.6f : 1.0f);
        }
        for (int iz = -half; iz <= half; iz++)
        {
            double z = iz * 0.5 - _treadmillScroll * 0.5;
            var a = orig + new Vector3D<double>(-half * 0.5, 0.003, z);
            var b = orig + new Vector3D<double>(half * 0.5, 0.003, z);
            pen.Line(a, b, GridColor, 1.0f);
        }

        // Stage 5A Ghost Reference Geometry (vault rail / vertical wall plane) so contact alignment reads immediately!
        if (_mode is PreviewMode.VaultSpeed or PreviewMode.VaultKong or PreviewMode.VaultLazy or PreviewMode.VaultDash or PreviewMode.VaultSafety
            && SkeletonHierarchy.IsAlive(_preview) && _preview.Has<CombatMovementComponent>())
        {
            ref readonly var pmv = ref _preview.Get<CombatMovementComponent>();
            float h = pmv.VaultObstacleHeight > 0.2f ? pmv.VaultObstacleHeight : 0.95f;
            float d = pmv.VaultObstacleDepth > 0.1f ? pmv.VaultObstacleDepth : 0.45f;
            float zOff = pmv.Mode == MovementMode.Vault ? float.Lerp(0.45f, -0.45f, pmv.VaultPhase) : 0.65f;
            var railCol = new Vector4(0.95f, 0.65f, 0.18f, 0.85f);
            Vector3D<double> P(double x, double y, double z) => orig + new Vector3D<double>(x, y, zOff + z);
            double hw = 0.85, hd = d * 0.5;
            pen.Line(P(-hw, h, -hd), P(hw, h, -hd), railCol, 2.0f);
            pen.Line(P(-hw, h,  hd), P(hw, h,  hd), railCol, 2.0f);
            pen.Line(P(-hw, h, -hd), P(-hw, h, hd), railCol, 1.6f);
            pen.Line(P( hw, h, -hd), P( hw, h, hd), railCol, 1.6f);
            pen.Line(P(-hw, 0, -hd), P(-hw, h, -hd), railCol with { W = 0.45f }, 1.2f);
            pen.Line(P( hw, 0, -hd), P( hw, h, -hd), railCol with { W = 0.45f }, 1.2f);
            pen.Line(P(-hw, 0,  hd), P(-hw, h,  hd), railCol with { W = 0.45f }, 1.2f);
            pen.Line(P( hw, 0,  hd), P( hw, h,  hd), railCol with { W = 0.45f }, 1.2f);
        }
        else if (_mode is PreviewMode.WallRunHoriz or PreviewMode.WallTicTac)
        {
            var wallCol = new Vector4(0.35f, 0.80f, 1.0f, 0.55f);
            double wx = -0.56; // Wall on RIGHT (-X in char space)
            for (int iy = 0; iy <= 4; iy++)
                pen.Line(orig + new Vector3D<double>(wx, iy * 0.5, -1.5), orig + new Vector3D<double>(wx, iy * 0.5, 1.5), wallCol, 1.4f);
            for (int iz = -3; iz <= 3; iz++)
                pen.Line(orig + new Vector3D<double>(wx, 0.0, iz * 0.5 - _treadmillScroll * 0.5), orig + new Vector3D<double>(wx, 2.0, iz * 0.5 - _treadmillScroll * 0.5), wallCol, 1.1f);
        }
        else if (_mode == PreviewMode.WallScramble)
        {
            var wallCol = new Vector4(0.35f, 0.80f, 1.0f, 0.55f);
            double wz = 0.56; // Wall straight in FRONT (+Z)
            for (int iy = 0; iy <= 5; iy++)
                pen.Line(orig + new Vector3D<double>(-1.0, iy * 0.45, wz), orig + new Vector3D<double>(1.0, iy * 0.45, wz), wallCol, 1.4f);
            for (int ix = -2; ix <= 2; ix++)
                pen.Line(orig + new Vector3D<double>(ix * 0.5, 0.0, wz), orig + new Vector3D<double>(ix * 0.5, 2.25, wz), wallCol, 1.1f);
        }
        else if (_mode is PreviewMode.LedgeClamber or PreviewMode.LedgeHang or PreviewMode.ExteriorClimb)
        {
            var wallCol = new Vector4(0.35f, 0.85f, 1.0f, 0.70f);
            double wz = 0.36;
            double lipY = _mode == PreviewMode.LedgeClamber && SkeletonHierarchy.IsAlive(_preview) && _preview.Has<CombatMovementComponent>()
                ? float.Lerp(1.84f, 0.04f, Math.Clamp(_preview.Get<CombatMovementComponent>().ClimbProgress / 0.78f, 0f, 1f))
                : 1.92;
            pen.Line(orig + new Vector3D<double>(-1.0, lipY, wz), orig + new Vector3D<double>(1.0, lipY, wz), new Vector4(1f, 0.82f, 0.25f, 0.95f), 2.8f);
            pen.Line(orig + new Vector3D<double>(-1.0, lipY, wz), orig + new Vector3D<double>(-1.0, lipY, wz + 0.9), wallCol, 1.6f);
            pen.Line(orig + new Vector3D<double>( 1.0, lipY, wz), orig + new Vector3D<double>( 1.0, lipY, wz + 0.9), wallCol, 1.6f);
            pen.Line(orig + new Vector3D<double>(-1.0, 0.0, wz), orig + new Vector3D<double>(-1.0, lipY, wz), wallCol with { W = 0.45f }, 1.2f);
            pen.Line(orig + new Vector3D<double>( 1.0, 0.0, wz), orig + new Vector3D<double>( 1.0, lipY, wz), wallCol with { W = 0.45f }, 1.2f);
        }
        else if (_mode == PreviewMode.PoleSwingLache)
        {
            var barCol = new Vector4(0.95f, 0.80f, 0.22f, 0.95f);
            pen.Line(orig + new Vector3D<double>(-1.1, 2.01, 0.0), orig + new Vector3D<double>(1.1, 2.01, 0.0), barCol, 3.0f);
        }
        else if (_mode is PreviewMode.PoleCornerWhip or PreviewMode.PoleClimb)
        {
            var barCol = new Vector4(0.95f, 0.80f, 0.22f, 0.95f);
            double px = _mode == PreviewMode.PoleCornerWhip ? 0.40 : 0.0;
            double pz = _mode == PreviewMode.PoleCornerWhip ? 0.16 : 0.24;
            pen.Line(orig + new Vector3D<double>(px, 0.0, pz), orig + new Vector3D<double>(px, 2.35, pz), barCol, 3.0f);
        }
        else if (_mode is PreviewMode.TrussInteriorCrawl or PreviewMode.UnderBeamSloth)
        {
            var trussCol = new Vector4(0.90f, 0.55f, 0.20f, 0.75f);
            double yTop = _mode == PreviewMode.UnderBeamSloth ? 1.68 : 0.92;
            double yBot = _mode == PreviewMode.UnderBeamSloth ? 1.68 : 0.10;
            for (int s = -1; s <= 1; s += 2)
            {
                double x = _mode == PreviewMode.UnderBeamSloth ? 0.0 : s * 0.42;
                pen.Line(orig + new Vector3D<double>(x, yTop, -1.3), orig + new Vector3D<double>(x, yTop, 1.3), trussCol, 2.2f);
                if (_mode == PreviewMode.TrussInteriorCrawl)
                {
                    pen.Line(orig + new Vector3D<double>(x, yBot, -1.3), orig + new Vector3D<double>(x, yBot, 1.3), trussCol, 2.2f);
                    for (int iz = -2; iz <= 1; iz++)
                    {
                        double z0 = iz * 0.60 - _treadmillScroll * 0.60;
                        pen.Line(orig + new Vector3D<double>(x, yBot, z0), orig + new Vector3D<double>(x, yTop, z0 + 0.60), trussCol with { W = 0.55f }, 1.4f);
                    }
                }
            }
        }
        else if (_mode == PreviewMode.ExternalForceCling && SkeletonHierarchy.IsAlive(_preview) && _preview.Has<ScrambleStateComponent>())
        {
            var sc = _preview.Get<ScrambleStateComponent>();
            var barCol = new Vector4(0.95f, 0.80f, 0.22f, 0.95f);
            pen.Line(orig + new Vector3D<double>(-0.9, 1.86, 0.28), orig + new Vector3D<double>(0.9, 1.86, 0.28), barCol, 3.0f);
            var fStart = orig + new Vector3D<double>(0.0, 1.25, 0.15);
            var fEnd = fStart + (sc.ExternalForceChar * 0.55f).ToDouble();
            pen.Line(fStart, fEnd, new Vector4(1.0f, 0.25f, 0.25f, 0.95f), 2.8f);
        }

        if (!_showOverlay || !_rigReady || !SkeletonHierarchy.IsAlive(_preview))
        {
            _view.EndDots();
            return;
        }

        // Dim skeleton bones
        foreach (var bone in _allBones)
        {
            if (!SkeletonHierarchy.IsAlive(bone) || !SkeletonHierarchy.TryGetParent(bone, out var parent) || !parent.Has<BoneComponent>()) continue;
            pen.Line(parent.Get<TransformComponent>().WorldMatrix.GetTranslation(), bone.Get<TransformComponent>().WorldMatrix.GetTranslation(), BoneColor, 1.1f);
        }

        // Live CoM crosshair, plumb line to floor, and foot/hand contact circles!
        if (_procedural.DebugSnapshots.TryGetValue(_preview, out var snap))
        {
            var rootOrig = orig + new Vector3D<double>(0.0, _jumpSimY, 0.0);
            var comW = rootOrig + snap.ComChar.ToDouble();
            var groundW = orig + new Vector3D<double>(snap.ComChar.X, 0.006, snap.ComChar.Z);
            pen.Line(comW, groundW, ComColor with { W = 0.7f }, 1.5f);
            pen.Circle(comW, Vector3.UnitX, Vector3.UnitY, 0.06f, ComColor, 16, 2.0f);
            pen.Circle(groundW, Vector3.UnitX, Vector3.UnitZ, 0.09f, ComColor, 18, 1.6f);

            if (snap.LeftFootTargetWorld.LengthSquared > 1e-4)
                pen.Circle(snap.LeftFootTargetWorld, Vector3.UnitX, Vector3.UnitZ, 0.07f, snap.LeftFootPinned ? ContactColor : AirColor, 16, 1.8f);
            if (snap.RightFootTargetWorld.LengthSquared > 1e-4)
                pen.Circle(snap.RightFootTargetWorld, Vector3.UnitX, Vector3.UnitZ, 0.07f, snap.RightFootPinned ? ContactColor : AirColor, 16, 1.8f);
            if (snap.LeftHandTargetWorld.LengthSquared > 1e-4)
                pen.Circle(snap.LeftHandTargetWorld, Vector3.UnitX, Vector3.UnitZ, 0.06f, snap.HandsPlanted ? ContactColor : AirColor, 16, 1.8f);
            if (snap.RightHandTargetWorld.LengthSquared > 1e-4)
                pen.Circle(snap.RightHandTargetWorld, Vector3.UnitX, Vector3.UnitZ, 0.06f, snap.HandsPlanted ? ContactColor : AirColor, 16, 1.8f);
            // Force-transfer vector lines from ground-locked contacts straight up into CoM!
            if (snap.FootPushOffLocked)
            {
                pen.Line(snap.LeftFootTargetWorld, comW, ContactColor, 2.2f);
                pen.Line(snap.RightFootTargetWorld, comW, ContactColor, 2.2f);
            }
            if (snap.HandGroundLocked)
            {
                pen.Line(snap.LeftHandTargetWorld, comW, ContactColor, 2.2f);
                pen.Line(snap.RightHandTargetWorld, comW, ContactColor, 2.2f);
            }
            if (snap.LeftKneePoleWorld.LengthSquared > 1e-4)
                pen.Circle(snap.LeftKneePoleWorld, Vector3.UnitX, Vector3.UnitY, 0.035f, PoleColor, 12, 1.4f);
            if (snap.RightKneePoleWorld.LengthSquared > 1e-4)
                pen.Circle(snap.RightKneePoleWorld, Vector3.UnitX, Vector3.UnitY, 0.035f, PoleColor, 12, 1.4f);
        }

        _view.EndDots();
    }

    // =========================================================================================================
    // Actions & Live Property Table
    // =========================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("proc:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_rigReady ? _preview.Get<ProceduralMotionConfigComponent>() : null, _rigReady ? MoveFields.ToDictionary(f => f.Name, f => (float)f.GetValue(_preview.Get<CombatMovementComponent>())!) : null], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        if (!_rigReady || was[0] is not ProceduralMotionConfigComponent config || was[1] is not Dictionary<string, float> move) return;
        _preview.Get<ProceduralMotionConfigComponent>() = config;
        object moving = _preview.Get<CombatMovementComponent>();
        foreach (var field in MoveFields) field.SetValue(moving, move[field.Name]);
        _preview.Get<CombatMovementComponent>() = (CombatMovementComponent)moving;
        _uiDirty = true;
    }

    private static readonly System.Reflection.FieldInfo[] MoveFields = new[]
    {
        nameof(CombatMovementComponent.WalkSpeed), nameof(CombatMovementComponent.RunSpeed), nameof(CombatMovementComponent.RollMinSpeed),
        nameof(CombatMovementComponent.RollMaxSpeed), nameof(CombatMovementComponent.RollFriction), nameof(CombatMovementComponent.RollRadius),
        nameof(CombatMovementComponent.RollRunSpeed), nameof(CombatMovementComponent.CrouchFrequency), nameof(CombatMovementComponent.CrouchDamping),
        nameof(CombatMovementComponent.PushAccel), nameof(CombatMovementComponent.BrakeAccel),
    }.Select(name => typeof(CombatMovementComponent).GetField(name)!).ToArray();

    /// <summary>Writes the values that were changed into the character's file.</summary>
    public bool Save()
    {
        if (!_rigReady) { SetStatus("The character isn't ready yet."); return false; }
        var fresh = Proto.SpawnFromPrototype(_previewProto);
        var config = fresh.Has<ProceduralMotionConfigComponent>() ? fresh.Get<ProceduralMotionConfigComponent>() : ProceduralMotionConfigComponent.Default;
        var move = fresh.Has<CombatMovementComponent>() ? fresh.Get<CombatMovementComponent>() : new CombatMovementComponent();
        DespawnEntity(fresh);
        try
        {
            string path = string.Empty;
            int count = SaveChanges("ProceduralMotionConfig", typeof(ProceduralMotionConfigComponent).GetFields(), config, _preview.Get<ProceduralMotionConfigComponent>(), ref path)
                + SaveChanges("CombatMovement", MoveFields, move, _preview.Get<CombatMovementComponent>(), ref path);
            Edits.Saved();
            SetStatus(count == 0 ? "Nothing was changed." : $"Saved {count} values of '{_previewProto}' to {Path.GetFileName(path)}. The next one that appears has them.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving the motion of '{_previewProto}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
            return false;
        }
    }

    private int SaveChanges(string component, IEnumerable<System.Reflection.FieldInfo> fields, object saved, object now, ref string path)
    {
        var changed = new Dictionary<string, string>();
        foreach (var f in fields)
        {
            if (f.IsStatic || f.IsLiteral) continue;
            if (f.FieldType != typeof(float) && f.FieldType != typeof(int) && f.FieldType != typeof(bool)) continue;
            var sVal = f.GetValue(saved);
            var nVal = f.GetValue(now);
            if (Equals(sVal, nVal) || nVal == null) continue;
            string key = YamlDotNet.Serialization.NamingConventions.CamelCaseNamingConvention.Instance.Apply(f.Name);
            changed[key] = nVal switch
            {
                float fl => PrototypeFileWriter.F(fl),
                bool b => b ? "true" : "false",
                _ => Convert.ToString(nVal, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
            };
        }
        if (changed.Count == 0) return 0;
        // A component of its own stands in for the parent's, so it starts with what the parent's has.
        var inherited = Proto.TryGetEntityPrototype(_previewProto)?.Components.FirstOrDefault(c => string.Equals(c.Key, component, StringComparison.OrdinalIgnoreCase)).Value;
        path = EntityFieldAuthoring.Save(_previewProto, component, changed, inherited, out string text);
        Proto.ReloadEntityComponent(_previewProto, component, text);
        return changed.Count;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(Edits.Changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("proc:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_drops != null && _drops.TryHandle(action, widget, text)) return;
        if (_table != null && _table.TryHandle(action, widget, text, _props, out int row, out bool changed))
        {
            _propIndex = row;
            if (!changed) return;
            SetStatus($"Updated {_props[row].Name} -> {_props[row].Show()}");
            return;
        }

        switch (action)
        {
            case "proc:pause":
                _paused = !_paused;
                break;
            case "proc:step":
                _paused = true;
                _stepOnce = true;
                break;
            case "proc:restart":
                RestartMode();
                break;
            case "proc:speed-cycle":
            {
                int idx = Array.FindIndex(SpeedPresets, s => MathF.Abs(s - _speedScale) < 0.02f);
                _speedScale = SpeedPresets[(idx + 1) % SpeedPresets.Length];
                break;
            }
            case "proc:overlay-toggle":
                _showOverlay = !_showOverlay;
                break;
            case "proc:heading-cycle":
            {
                int idx = Array.FindIndex(HeadingPresets, h => MathF.Abs(h - _headingDeg) < 2f);
                _headingDeg = HeadingPresets[(idx + 1) % HeadingPresets.Length];
                break;
            }
            case "proc:testspeed-cycle":
            {
                int idx = Array.FindIndex(TestSpeedPresets, s => MathF.Abs(s - _testSpeed) < 0.25f);
                _testSpeed = TestSpeedPresets[(idx + 1) % TestSpeedPresets.Length];
                RestartMode();
                SetStatus($"Test approach speed -> {_testSpeed:0.0} m/s");
                break;
            }
            case "proc:reset":
                if (SkeletonHierarchy.IsAlive(_preview))
                {
                    _preview.Get<ProceduralMotionConfigComponent>() = ProceduralMotionConfigComponent.Default;
                    SetStatus("Reset ProceduralMotionConfig to defaults.");
                }
                break;
            case "proc:save":
                Save();
                break;
            case "proc:apply-world":
                ApplyConfigToLiveWorld();
                break;
        }
    }

    private void ApplyConfigToLiveWorld()
    {
        if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<ProceduralMotionConfigComponent>()) return;
        var cfg = _preview.Get<ProceduralMotionConfigComponent>();
        var pmv = _preview.Get<CombatMovementComponent>();
        int count = 0;
        var q = new QueryDescription().WithAll<CombatMovementComponent>();
        Core.World.Query(in q, (Entity e, ref CombatMovementComponent mv) =>
        {
            if (e == _preview || !mv.PlayerControlled) return;
            if (e.Has<ProceduralMotionConfigComponent>()) e.Get<ProceduralMotionConfigComponent>() = cfg;
            else AddComponent(e, cfg);
            mv.WalkSpeed = pmv.WalkSpeed;
            mv.RunSpeed = pmv.RunSpeed;
            mv.PushAccel = pmv.PushAccel;
            mv.BrakeAccel = pmv.BrakeAccel;
            mv.RollMinSpeed = pmv.RollMinSpeed;
            mv.RollMaxSpeed = pmv.RollMaxSpeed;
            mv.RollFriction = pmv.RollFriction;
            mv.RollRadius = pmv.RollRadius;
            mv.RollRunSpeed = pmv.RollRunSpeed;
            mv.CrouchFrequency = pmv.CrouchFrequency;
            mv.CrouchDamping = pmv.CrouchDamping;
            count++;
        });
        SetStatus(count > 0 ? $"Applied live config to {count} player entity(s)!" : "No live player in world yet (kept on editor rig).");
    }

    private EditorDropdowns MakeDropdowns()
    {
        var d = new EditorDropdowns(Proto, _interaction, "proc");
        d.Add("proto", "ProtoLabel", () => _protoIds, () => _protoIds.IndexOf(_previewProto), i => _leaveGuard.Switch(Edits.Changed, _protoIds[i], SetStatus, LoadPrototype));
        d.Add("mode", "ModeLabel", Enum.GetNames<PreviewMode>, () => (int)_mode, i => { _mode = (PreviewMode)i; RestartMode(); });
        d.Add("cat", "CategoryLabel", Enum.GetNames<ParamCategory>, () => (int)_category, i => { _category = (ParamCategory)i; RebuildProps(); });
        return d;
    }

    private void RebuildProps()
    {
        _props.Clear();
        if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<ProceduralMotionConfigComponent>() || !_preview.Has<CombatMovementComponent>()) return;

        // Helper for struct mutation by ref!
        void CfgRow(string name, string unit, Func<ProceduralMotionConfigComponent, float> get, Func<ProceduralMotionConfigComponent, float, ProceduralMotionConfigComponent> with, float min, float max)
        {
            _props.Add(new Prop(
                name,
                () => SkeletonHierarchy.IsAlive(_preview) ? $"{get(_preview.Get<ProceduralMotionConfigComponent>()):0.###}{unit}" : "-",
                SetNumber: v =>
                {
                    if (!SkeletonHierarchy.IsAlive(_preview) || !float.IsFinite(v)) return;
                    ref var c = ref _preview.Get<ProceduralMotionConfigComponent>();
                    c = with(c, Math.Clamp(v, min, max));
                }));
        }

        void MoveRow(string name, string unit, Func<CombatMovementComponent, float> get, Func<CombatMovementComponent, float, CombatMovementComponent> with, float min, float max)
        {
            _props.Add(new Prop(
                name,
                () => SkeletonHierarchy.IsAlive(_preview) ? $"{get(_preview.Get<CombatMovementComponent>()):0.###}{unit}" : "-",
                SetNumber: v =>
                {
                    if (!SkeletonHierarchy.IsAlive(_preview) || !float.IsFinite(v)) return;
                    ref var m = ref _preview.Get<CombatMovementComponent>();
                    m = with(m, Math.Clamp(v, min, max));
                }));
        }

        _props.Add(new Prop(
            "TestSpeed",
            () => $"{_testSpeed:0.##} m/s",
            SetNumber: v =>
            {
                if (!float.IsFinite(v)) return;
                _testSpeed = Math.Clamp(v, 1.2f, 10.0f);
                RestartMode();
            }));

        if (_category is ParamCategory.All or ParamCategory.Parkour)
        {
            CfgRow("VaultSpeedRetain", "x", c => c.VaultSpeedRetention, (c, v) => { c.VaultSpeedRetention = v; return c; }, 0.55f, 1.08f);
            CfgRow("VaultMinHeight", " m", c => c.VaultMinHeight, (c, v) => { c.VaultMinHeight = v; return c; }, 0.30f, 0.80f);
            CfgRow("VaultMaxHeight", " m", c => c.VaultMaxHeight, (c, v) => { c.VaultMaxHeight = v; return c; }, 0.90f, 1.55f);
            CfgRow("WallRunBankDeg", " deg", c => c.WallRunBankDeg, (c, v) => { c.WallRunBankDeg = v; return c; }, 10f, 48f);
            CfgRow("WallTrailHandW", "", c => c.WallRunTrailHandWeight, (c, v) => { c.WallRunTrailHandWeight = v; return c; }, 0f, 1f);
            CfgRow("TicTacDur", " s", c => c.TicTacDuration, (c, v) => { c.TicTacDuration = v; return c; }, 0.08f, 0.24f);
            CfgRow("TicTacKickOut", " m/s", c => c.TicTacKickOut, (c, v) => { c.TicTacKickOut = v; return c; }, 2.5f, 9.0f);
            CfgRow("TicTacKickUp", " m/s", c => c.TicTacKickUp, (c, v) => { c.TicTacKickUp = v; return c; }, 2.5f, 9.0f);
        }

        if (_category is ParamCategory.All or ParamCategory.Jump)
        {
            CfgRow("JumpTakeoffDur", " s", c => c.JumpTakeoffDuration, (c, v) => { c.JumpTakeoffDuration = v; return c; }, 0.04f, 0.28f);
            CfgRow("JumpGatherDropY", " m", c => c.JumpGatherDropY, (c, v) => { c.JumpGatherDropY = v; return c; }, 0.06f, 0.45f);
            CfgRow("JumpArmSwingDeg", " deg", c => c.JumpArmSwingDeg, (c, v) => { c.JumpArmSwingDeg = v; return c; }, 40f, 155f);
            CfgRow("JumpRunKneeDrive", " m", c => c.JumpRunKneeDrive, (c, v) => { c.JumpRunKneeDrive = v; return c; }, 0.10f, 0.58f);
            CfgRow("JumpLandingDur", " s", c => c.JumpLandingDuration, (c, v) => { c.JumpLandingDuration = v; return c; }, 0.10f, 0.50f);
            CfgRow("JumpCoyoteTime", " s", c => c.JumpCoyoteTime, (c, v) => { c.JumpCoyoteTime = v; return c; }, 0.0f, 0.25f);
        }

        if (_category is ParamCategory.All or ParamCategory.MgsvControl)
        {
            CfgRow("MgsvAccel", " m/s2", c => c.MgsvAccel, (c, v) => { c.MgsvAccel = v; return c; }, 5f, 35f);
            CfgRow("MgsvDecel", " m/s2", c => c.MgsvDecel, (c, v) => { c.MgsvDecel = v; return c; }, 5f, 35f);
            CfgRow("CrouchRunSpeed", " m/s", c => c.CrouchRunSpeed, (c, v) => { c.CrouchRunSpeed = v; return c; }, 1.5f, 6.5f);
            CfgRow("BrakeSlideMinSpd", " m/s", c => c.BrakeSlideMinSpeed, (c, v) => { c.BrakeSlideMinSpeed = v; return c; }, 1.8f, 6.5f);
            CfgRow("BrakeSlideFric", " m/s2", c => c.BrakeSlideFriction, (c, v) => { c.BrakeSlideFriction = v; return c; }, 5f, 32f);
            CfgRow("PivotReversalDeg", " deg", c => c.PivotReversalDeg, (c, v) => { c.PivotReversalDeg = v; return c; }, 90f, 170f);
            CfgRow("DolphinDiveSpd", " m/s", c => c.DolphinDiveSpeed, (c, v) => { c.DolphinDiveSpeed = v; return c; }, 3.0f, 10.0f);
            CfgRow("DolphinDiveDur", " s", c => c.DolphinDiveDuration, (c, v) => { c.DolphinDiveDuration = v; return c; }, 0.30f, 1.2f);
            CfgRow("InertializeDur", " s", c => c.InertializeDuration, (c, v) => { c.InertializeDuration = v; return c; }, 0.04f, 0.35f);
        }

        if (_category is ParamCategory.All or ParamCategory.DiveAndRoll)
        {
            CfgRow("DiveLeapMinSpeed", " m/s", c => c.DiveLeapMinSpeed, (c, v) => { c.DiveLeapMinSpeed = v; return c; }, 1.0f, 8.0f);
            CfgRow("WalkDriveMaxTime", " s", c => c.WalkDriveMaxTime, (c, v) => { c.WalkDriveMaxTime = v; return c; }, 0.04f, 0.8f);
            CfgRow("DiveLeapDuration", " s", c => c.DiveLeapDuration, (c, v) => { c.DiveLeapDuration = v; return c; }, 0.08f, 0.8f);
            CfgRow("DivePushOffFrac", "", c => c.DivePushOffFraction, (c, v) => { c.DivePushOffFraction = v; return c; }, 0.14f, 0.55f);
            CfgRow("DiveLeapHeight", " m", c => c.DiveLeapHeight, (c, v) => { c.DiveLeapHeight = v; return c; }, 0.02f, 0.85f);
            CfgRow("DiveLeapPitch", " deg", c => c.DiveLeapPitchDeg, (c, v) => { c.DiveLeapPitchDeg = v; return c; }, 20f, 85f);
            CfgRow("DiveLeapBoost", "x", c => c.DiveLeapSpeedBoost, (c, v) => { c.DiveLeapSpeedBoost = v; return c; }, 0.9f, 1.8f);
            CfgRow("SpeedAngleStr", "", c => c.SpeedAngleStrength, (c, v) => { c.SpeedAngleStrength = v; return c; }, 0.0f, 2.0f);
            CfgRow("HandCatchDuration", " s", c => c.HandCatchDuration, (c, v) => { c.HandCatchDuration = v; return c; }, 0.05f, 0.5f);
            CfgRow("CatchElbowFlex", " deg", c => c.CatchElbowFlexDeg, (c, v) => { c.CatchElbowFlexDeg = v; return c; }, 20f, 135f);
            CfgRow("RollComHeight", " m", c => c.RollComHeight, (c, v) => { c.RollComHeight = v; return c; }, 0.36f, 0.65f);
            CfgRow("RollDiagonalYaw", " deg", c => c.RollDiagonalYawDeg, (c, v) => { c.RollDiagonalYawDeg = v; return c; }, 0f, 45f);
            CfgRow("RollHeadTuckPitch", " deg", c => c.RollHeadTuckPitchDeg, (c, v) => { c.RollHeadTuckPitchDeg = v; return c; }, 10f, 75f);
            CfgRow("RollHeadSafeYaw", " deg", c => c.RollHeadSafeYawDeg, (c, v) => { c.RollHeadSafeYawDeg = v; return c; }, 0f, 65f);
            CfgRow("RollSteerRate", " rad/s", c => c.RollSteerRate, (c, v) => { c.RollSteerRate = v; return c; }, 0.5f, 15f);
        }

        if (_category is ParamCategory.All or ParamCategory.HandPushExit)
        {
            CfgRow("HandPushBlockDur", " s", c => c.HandPushBlockDuration, (c, v) => { c.HandPushBlockDuration = v; return c; }, 0.05f, 0.4f);
            CfgRow("HandPushFlightDur", " s", c => c.HandPushFlightDuration, (c, v) => { c.HandPushFlightDuration = v; return c; }, 0.14f, 0.9f);
            CfgRow("HandPushJumpH", " m", c => c.HandPushJumpHeight, (c, v) => { c.HandPushJumpHeight = v; return c; }, 0.10f, 1.2f);
            CfgRow("HandPushFwdBoost", "x", c => c.HandPushForwardBoost, (c, v) => { c.HandPushForwardBoost = v; return c; }, 0.9f, 1.8f);
        }

        if (_category is ParamCategory.All or ParamCategory.RightingAndCrawl)
        {
            CfgRow("RightingProneDur", " s", c => c.RightingProneDuration, (c, v) => { c.RightingProneDuration = v; return c; }, 0.30f, 2.0f);
            CfgRow("RightingSupineDur", " s", c => c.RightingSupineDuration, (c, v) => { c.RightingSupineDuration = v; return c; }, 0.35f, 2.2f);
            CfgRow("CrawlDropDur", " s", c => c.CrawlDropDuration, (c, v) => { c.CrawlDropDuration = v; return c; }, 0.25f, 1.6f);
            CfgRow("CrawlFlipDur", " s", c => c.CrawlFlipDuration, (c, v) => { c.CrawlFlipDuration = v; return c; }, 0.22f, 1.4f);
            CfgRow("CrawlTurnRate", " deg/s", c => c.CrawlTurnRateDeg, (c, v) => { c.CrawlTurnRateDeg = v; return c; }, 60f, 360f);
            CfgRow("RightingSteerAt", "", c => c.RightingSteerPhase, (c, v) => { c.RightingSteerPhase = v; return c; }, 0.35f, 0.95f);
        }

        if (_category is ParamCategory.All or ParamCategory.GaitAndCrouch)
        {
            CfgRow("CrouchDropY", " m", c => c.CrouchDropY, (c, v) => { c.CrouchDropY = v; return c; }, 0.10f, 0.65f);
            CfgRow("CrouchBackZ", " m", c => c.CrouchBackZ, (c, v) => { c.CrouchBackZ = v; return c; }, 0.0f, 0.35f);
            CfgRow("CrouchSpinePitch", " deg", c => c.CrouchSpinePitchDeg, (c, v) => { c.CrouchSpinePitchDeg = v; return c; }, 0f, 60f);
            CfgRow("CrouchChestPitch", " deg", c => c.CrouchChestPitchDeg, (c, v) => { c.CrouchChestPitchDeg = v; return c; }, 0f, 50f);
            CfgRow("CrouchHeadFwdZ", " m", c => c.CrouchHeadForwardZ, (c, v) => { c.CrouchHeadForwardZ = v; return c; }, 0f, 0.50f);
            CfgRow("CrouchHipRise", " deg", c => c.CrouchHipRiseDeg, (c, v) => { c.CrouchHipRiseDeg = v; return c; }, 0f, 25f);
            CfgRow("CrouchHipYaw", " deg", c => c.CrouchHipYawDeg, (c, v) => { c.CrouchHipYawDeg = v; return c; }, 0f, 25f);
            CfgRow("WalkBounceAmp", " m", c => c.WalkBounceAmp, (c, v) => { c.WalkBounceAmp = v; return c; }, 0f, 0.08f);
            CfgRow("RunBounceAmp", " m", c => c.RunBounceAmp, (c, v) => { c.RunBounceAmp = v; return c; }, 0f, 0.10f);
            CfgRow("ArmSwingWalk", " deg", c => c.ArmSwingWalkDeg, (c, v) => { c.ArmSwingWalkDeg = v; return c; }, 0f, 60f);
            CfgRow("ArmSwingRun", " deg", c => c.ArmSwingRunDeg, (c, v) => { c.ArmSwingRunDeg = v; return c; }, 0f, 90f);
            CfgRow("ArmElbowRun", " deg", c => c.ArmElbowRunDeg, (c, v) => { c.ArmElbowRunDeg = v; return c; }, 20f, 130f);
            CfgRow("GaitRespHz", " Hz", c => c.GaitSpeedResponseHz, (c, v) => { c.GaitSpeedResponseHz = v; return c; }, 1.5f, 12f);
        }

        if (_category is ParamCategory.All or ParamCategory.MovementPhysics)
        {
            MoveRow("WalkSpeed", " m/s", m => m.WalkSpeed, (m, v) => { m.WalkSpeed = v; return m; }, 0.5f, 6f);
            MoveRow("RunSpeed", " m/s", m => m.RunSpeed, (m, v) => { m.RunSpeed = v; return m; }, 1.5f, 14f);
            MoveRow("RollMinSpeed", " m/s", m => m.RollMinSpeed, (m, v) => { m.RollMinSpeed = v; return m; }, 1.0f, 8f);
            MoveRow("RollMaxSpeed", " m/s", m => m.RollMaxSpeed, (m, v) => { m.RollMaxSpeed = v; return m; }, 3.0f, 16f);
            MoveRow("RollFriction", " m/s2", m => m.RollFriction, (m, v) => { m.RollFriction = v; return m; }, 0f, 8f);
            MoveRow("RollRadius", " m", m => m.RollRadius, (m, v) => { m.RollRadius = v; return m; }, 0.25f, 0.70f);
            MoveRow("RollRunSpeed", " m/s", m => m.RollRunSpeed, (m, v) => { m.RollRunSpeed = v; return m; }, 0.5f, 5f);
            MoveRow("CrouchFreq", " Hz", m => m.CrouchFrequency, (m, v) => { m.CrouchFrequency = v; return m; }, 0.8f, 10f);
            MoveRow("CrouchDamp", "", m => m.CrouchDamping, (m, v) => { m.CrouchDamping = v; return m; }, 0.2f, 2f);
            MoveRow("PushAccel", " m/s2", m => m.PushAccel, (m, v) => { m.PushAccel = v; return m; }, 2f, 40f);
            MoveRow("BrakeAccel", " m/s2", m => m.BrakeAccel, (m, v) => { m.BrakeAccel = v; return m; }, 2f, 40f);
        }

        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
    }

    private void PollEditorHotkeys()
    {
        if (InputActions.IsPressedInEditor(GameAction.EditorPlayPause)) Handle("proc:pause");
        if (InputActions.IsPressedInEditor(GameAction.EditorStepFrame)) Handle("proc:step");
        if (InputActions.IsPressedInEditor(GameAction.EditorRestart)) Handle("proc:restart");
        if (InputActions.IsPressedInEditor(GameAction.EditorSlowMo)) Handle("proc:speed-cycle");
        if (InputActions.IsPressedInEditor(GameAction.EditorToggleOverlay)) Handle("proc:overlay-toggle");
        if (InputActions.IsPressedInEditor(GameAction.EditorCycleHeading)) Handle("proc:heading-cycle");

        if (InputActions.IsPressedInEditor(GameAction.EditorPrevMode))
        {
            var modes = Enum.GetValues<PreviewMode>();
            _mode = modes[((int)_mode - 1 + modes.Length) % modes.Length];
            RestartMode();
            _uiDirty = true;
        }
        else if (InputActions.IsPressedInEditor(GameAction.EditorNextMode))
        {
            var modes = Enum.GetValues<PreviewMode>();
            _mode = modes[((int)_mode + 1) % modes.Length];
            RestartMode();
            _uiDirty = true;
        }
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_protoLabel, _previewProto.Length > 0 ? _previewProto : "(none)");
        SetText(_modeLabel, _mode.ToString());
        SetText(_catLabel, _category.ToString());
        SetText(_pauseButton, _paused ? "Play" : "Pause");
        SetText(_speedButton, $"{_speedScale:0.00}x");
        SetText(_overlayButton, _showOverlay ? "Overlay: ON" : "Overlay: OFF");
        SetText(_headingButton, $"Heading: {_headingDeg:0} deg");
        SetText(_testSpeedButton, $"Test Spd: {_testSpeed:0.0} m/s");

        if (_helpRevision != InputActions.Revision)
        {
            _helpRevision = InputActions.Revision;
            SetText(_helpLabel,
                $"{InputActions.Describe(GameAction.EditorOrbit)}: orbit   " +
                $"{InputActions.Describe(GameAction.EditorPan)}: pan   wheel: zoom   " +
                $"{InputActions.Short(GameAction.EditorPlayPause)}: pause   " +
                $"{InputActions.Short(GameAction.EditorStepFrame)}: step   " +
                $"{InputActions.Short(GameAction.EditorRestart)}: restart   " +
                $"{InputActions.Short(GameAction.EditorSlowMo)}: speed   " +
                $"{InputActions.Short(GameAction.EditorToggleOverlay)}: overlay   " +
                $"{InputActions.Short(GameAction.EditorCycleHeading)}: heading   " +
                $"{InputActions.Short(GameAction.EditorPrevMode)}/{InputActions.Short(GameAction.EditorNextMode)}: mode");
        }

        if (_rigReady && SkeletonHierarchy.IsAlive(_preview) && _preview.Has<CombatMovementComponent>())
        {
            ref readonly var mv = ref _preview.Get<CombatMovementComponent>();
            var hasSnap = _procedural.DebugSnapshots.TryGetValue(_preview, out var snap);
            string phase = mv.Mode == MovementMode.Swim && _preview.Has<SwimPoseStateComponent>()
                ? $"Swim:{_mode} (tread={_preview.Get<SwimPoseStateComponent>().Tread:0.00}, stroke={_preview.Get<SwimPoseStateComponent>().Stroke:0.00})"
                : mv.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb
                ? $"Clamber:{mv.Mode} (prog={mv.ClimbProgress * 100f:0}%)"
                : mv.CrawlBarrelRolling
                ? $"MGSV Crawl BarrelRoll ({mv.CrawlBarrelRollTime / MathF.Max(0.1f, mv.CrawlBarrelRollDuration) * 100f:0}%)"
                : mv.CrawlAiming
                ? $"MGSV Crawl ADS (aim={mv.CrawlAimYawRad * 180f / MathF.PI:+0;-0} deg, supine={mv.CrawlSupineBlend * 100f:0}%)"
                : mv.Mode == MovementMode.PoleSwing && mv.PoleKind != PoleActionKind.None
                ? $"Pole:{mv.PoleKind} (ang={mv.PoleAngle * 180f / MathF.PI:0} deg)"
                : mv.Mode == MovementMode.Scramble && _preview.Has<ScrambleStateComponent>()
                ? $"Truss:{_preview.Get<ScrambleStateComponent>().Posture} / {_preview.Get<ScrambleStateComponent>().SlipState} (Load={_preview.Get<ScrambleStateComponent>().LoadRatio:0.00}x)"
                : mv.Mode == MovementMode.Vault && mv.VaultKind != VaultKind.None
                ? $"Vault:{mv.VaultKind} ({mv.VaultPhase * 100f:0}%)"
                : mv.TicTacTimer > 0f
                ? $"Wall:TicTacKick ({(1f - mv.TicTacTimer / MathF.Max(0.05f, mv.TicTacDuration)) * 100f:0}%)"
                : mv.Mode == MovementMode.WallRun
                ? (mv.WallIsFront ? "Wall:VerticalScramble" : "Wall:HorizontalRun (TrailHand)")
                : mv.JumpPhase != JumpPhase.None
                ? $"Jump:{mv.JumpPhase} (Y={_jumpSimY:0.00}m, vUp={_simVel.Y:+0.0;-0.0}m/s)"
                : mv.LocoAction != LocomotionAction.None
                ? $"MGSV:{mv.LocoAction} ({mv.LocoActionPhase * 100f:0}%)"
                : mv.PostureTransition != PostureTransition.None
                ? $"{mv.PostureTransition} ({mv.PosturePhase * 100f:0}%)"
                : mv.Maneuver == Maneuver.Roll
                ? $"{mv.RollStyle} ({mv.RollAngle:0} deg, sub={mv.RollSubPhase:0.00})"
                : mv.Handstand != HandstandPhase.None ? $"Handstand:{mv.Handstand}"
                : mv.CrawlWeight > 0.2f ? (mv.CrawlSupine ? "BackCrawl" : "FrontCrawl")
                : mv.Crouch > 0.2f ? $"Crouch ({mv.Crouch:0.00})" : "Upright";
            string lockTag = hasSnap && snap.FootPushOffLocked ? "FEET LOCKED"
                : hasSnap && snap.HandGroundLocked ? "HANDS LOCKED" : "FREE/AIR";
            string comStr = hasSnap ? $"CoM Y={snap.ComChar.Y:0.00}m  Elev={snap.LaunchElevationDeg:0}deg  [{lockTag}]" : "";
            SetText(_readout, $"State: {phase}\nSpeed: {_simVel.Length():0.00} m/s   Heading: {mv.RollHeading * 180f / MathF.PI:0} deg\n{comStr}");
        }
    }

    private void SetStatus(string text) { _statusText = text; _uiDirty = true; }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
