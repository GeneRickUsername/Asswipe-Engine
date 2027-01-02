using Asswipe.Shared.Data.Gravity;
using System.Numerics;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components.UI;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Weapons;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Weapons;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Diagnostics;

/// <summary>
/// In-game debug drawing on a full-screen canvas over the game view with <see cref="OverlayPen"/>: every link, target,
/// aim, lane and trajectory is drawn directly as a <b>line</b> (targets as dots), on top of the scene, with no
/// per-frame occlusion queries.
///
/// Overlay / -10: after the frame's camera and final pose, just before WidgetRenderSystem draws the widgets.
/// </summary>
public sealed class DebugOverlaySystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatMovementSystem _movement = default!;
    [Dependency] private CombatActionSystem _combat = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private SecondaryMotionSystem _secondary = default!;
    [Dependency] private WeaponDynamicsSystem _weaponDynamics = default!;
    [Dependency] private SoundOverlay _soundOverlay = default!;
    [Dependency] private ProceduralAnimationSystem _procAnim = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private Ground.FoliageRenderSystem _foliage = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -10;

    public const string CanvasWidget = "DebugOverlayCanvas";

    public DebugOverlayLayers Layers;
    [Dependency] private WearSystem _wear = default!;
    [Dependency] private AltClickSystem _click = default!;
    private Entity _clickPanel = Entity.Null;
    public bool ClickPanelVisible => _clickPanel.IsAlive() && _clickPanel.Get<WidgetComponent>().Visible;

    private Entity _contactPanel = Entity.Null;

    private void DrawClick()
    {
        bool enabled = (Layers & DebugOverlayLayers.Click) != 0;
        if (_contactPanel.IsAlive()) _contactPanel.Get<WidgetComponent>().Visible = false;
        _click.Inspect = enabled;
        if (!enabled)
        {
            if (_clickPanel.IsAlive()) _clickPanel.Get<WidgetComponent>().Visible = false;
            return;
        }
        if (!_clickPanel.IsAlive()) _clickPanel = Proto.SpawnWidget("DebugClickPanel", layer: 4);
        if (!_clickPanel.IsAlive()) return;
        _clickPanel.Get<WidgetComponent>().Visible = true;
        void Row(string name, string value)
        {
            var row = Proto.FindWidget(_clickPanel, name);
            if (row.IsAlive()) row.Get<WidgetTextComponent>().Text = value;
        }
        int split = _click.Hover.IndexOf('\n');
        Row("Input", split < 0 ? _click.Hover : _click.Hover[..split]);
        Row("Hover", "Aim    " + _click.Hover[(split + 1)..]);
        Row("Last", "Last   " + _click.Last);
        var actor = _click.LocalPlayer();
        var (side, along) = Upright.Floor(actor != Entity.Null && actor.Has<TransformComponent>() ? CombatMovementSystem.UpOf(actor) : Vector3.UnitY);
        if (actor != Entity.Null && _click.Feet is { } feet && _click.Radius > 0)
        {
            if (actor != Entity.Null && actor.Has<Asswipe.Shared.Components.Inventory.ArmorSocketsComponent>())
                foreach (var socket in actor.Get<Asswipe.Shared.Components.Inventory.ArmorSocketsComponent>().Sockets)
                    if (_wear.SocketPoint(actor, socket, out var center)) Pen.Point(center, SkeletonColor, 7f);
            var rig = Asswipe.Client.Systems.Hands.HandReachSystem.Config(actor);
            var up = CombatMovementSystem.UpOf(actor).ToDouble();
            var bottom = feet - up * rig.ReachBelow;
            var top = feet + up * rig.ReachHeight;
            Pen.Circle(bottom, side, along, _click.Radius, LaneColor, 48);
            Pen.Circle(top, side, along, _click.Radius, LaneColor, 48);
            foreach (var axis in new[] { side, -side, along, -along })
            {
                var offset = (axis * _click.Radius).ToDouble();
                Pen.Line(bottom + offset, top + offset, LaneColor);
            }
            if (_click.Marker is { } point)
            {
                var color = _click.InRange ? SpringTargetColor : AimColor;
                Pen.Line(feet, point, color);
                Pen.Point(point, color, 10);
                if (_click.RayPoint is { } ray)
                {
                    Pen.Line(ray, point, SkeletonColor);
                    Pen.Point(ray, SkeletonColor, 5);
                }
            }
        }
        if (_click.LastMarker is { } last) Pen.Circle(last, side, along, 0.09f, IkColor);
    }

    public OverlayPen Pen { get; } = new();
    private Entity _canvas = Entity.Null;

    private static readonly Vector4 SkeletonColor = new(0.35f, 0.9f, 1f, 0.95f);
    private static readonly Vector4 IkColor = new(1f, 0.82f, 0.2f, 0.95f);
    private static readonly Vector4 IkRotColor = new(1f, 0.5f, 0.15f, 0.95f);
    private static readonly Vector4 AimColor = new(1f, 0.25f, 0.3f, 0.95f);
    private static readonly Vector4 LaneColor = new(0.3f, 0.85f, 1f, 0.55f);
    private static readonly Vector4 LaneEndColor = new(1f, 0.35f, 0.3f, 0.95f);
    /// <summary>An Arena end (walk off into free movement): green, with an arrow pointing out of the track.</summary>
    private static readonly Vector4 LaneArenaEndColor = new(0.4f, 1f, 0.45f, 0.95f);
    private readonly List<(Vector3 Center, Quaternion Rotation, Vector3 HalfExtents)> _laneZones = new();
    private static readonly Vector4 ZoneColor = new(0.6f, 1f, 0.4f, 0.75f);
    private static readonly Vector4 SweepMissColor = new(1f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 SweepHitColor = new(1f, 0.2f, 0.2f, 1f);
    private static readonly Vector4 SpringTargetColor = new(0.4f, 1f, 0.5f, 0.95f);
    private static readonly Vector4 SpringTipColor = new(1f, 0.45f, 0.9f, 0.95f);
    /// <summary>Seconds a sweep stays drawn.</summary>
    public float SweepLife = 0.5f;
    /// <summary>Points kept in each spring trail.</summary>
    public int SpringTrailLength = 24;
    private readonly Dictionary<(Entity Rig, int Index), Queue<Vector3D<double>>> _springTrails = new();
    private readonly List<(Entity Rig, int Index)> _trailKeys = new();
    private readonly List<(Entity Rig, bool Left, Vector3 Offset, Vector3 Velocity, bool OnLine)> _weaponSprings = new();
    /// <summary>Trail keys of weapon springs start here (soft bone indices are below).</summary>
    private const int WeaponTrailBase = 1000;
    private readonly HashSet<(Entity Rig, int Index)> _trailSeen = new();
    private Vector3D<double>[] _trailBuffer = new Vector3D<double>[32];
    private static readonly Vector4 TrajectoryColor = new(0.85f, 0.5f, 1f, 0.95f);

    private static readonly QueryDescription Rigs = new QueryDescription().WithAll<SkeletonComponent, TransformComponent>();
    private static readonly QueryDescription Chains = new QueryDescription().WithAll<FabrikChainSourceComponent, TransformComponent>();
    private static readonly QueryDescription Aims = new QueryDescription().WithAll<AimComponent, TransformComponent>();
    private static readonly QueryDescription Movers = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private static readonly QueryDescription Reactors = new QueryDescription().WithAll<HitReactionComponent, TransformComponent>();
    private static readonly QueryDescription FirearmViewers = new QueryDescription().WithAll<FirearmComponent, FirearmViewComponent, TransformComponent>();
    private static readonly QueryDescription Tracks = new QueryDescription().WithAll<LaneTrackComponent, TransformComponent>();
    private static readonly QueryDescription Zones = new QueryDescription().WithAll<FreeRoamZoneComponent, TransformComponent>();

    private readonly List<Entity> _entities = new();
    private readonly List<Entity> _bones = new();
    private readonly Dictionary<string, Entity> _boneMap = new(StringComparer.Ordinal);
    private readonly Vector3D<double>[] _path = new Vector3D<double>[33];

    public override void RegisterSystem()
    {
        RegisterSweepRadius();
        _console.Commands.Register("overlay", "overlay [foliage|colliders|anim|com|recovery|recoil|roadmap|skeleton|ik|aim|firearm|lanes|trajectory|sweeps|springs|blades|click|strikes|sound|all|off]",
            "Toggle debug drawing over the game (lines drawn on top, no occlusion tests). 'foliage' (or F9) shows skeletal foliage wind bones; 'colliders' (or F10) shows Bepu physics wireframes; 'anim' shows procedural locomotion/roll/feet/poles; 'roadmap' toggles anim+com+recovery+recoil.", ctx =>
            {
                if (ctx.Args.Length == 0) { ctx.Print($"overlay: {Layers}"); return; }
                foreach (var arg in ctx.Args)
                {
                    switch (arg.ToLowerInvariant())
                    {
                        case "off": case "none": Layers = DebugOverlayLayers.None; break;
                        case "all": Layers = DebugOverlayLayers.All; break;
                        case "foliagebones": Layers ^= DebugOverlayLayers.Foliage; break;
                        case "roadmap": Layers ^= DebugOverlayLayers.Anim | DebugOverlayLayers.Com | DebugOverlayLayers.Recovery | DebugOverlayLayers.Recoil; break;
                        default:
                            if (!Enum.TryParse<DebugOverlayLayers>(arg, true, out var layer)) { ctx.Error($"Unknown overlay layer '{arg}'."); return; }
                            Layers ^= layer;
                            break;
                    }
                }
                ctx.Success($"overlay: {Layers}");
            });
    }

    private void RegisterSweepRadius()
    {
        _console.Commands.Register("sweepradius", "sweepradius [armed|unarmed] [metres]",
            "Show or set the default combat sweep radius (a weapon's own SweepRadius overrides it).", ctx =>
            {
                if (ctx.Args.Length == 0) { ctx.Print($"sweepradius: armed {_combat.SweepRadius:0.000} m, unarmed {_combat.UnarmedSweepRadius:0.000} m"); return; }
                bool armed = ctx.Args[0].Equals("armed", StringComparison.OrdinalIgnoreCase);
                if (!armed && !ctx.Args[0].Equals("unarmed", StringComparison.OrdinalIgnoreCase)) { ctx.Error("Use 'armed' or 'unarmed'."); return; }
                if (ctx.Args.Length < 2) { ctx.Print($"sweepradius {ctx.Args[0]}: {(armed ? _combat.SweepRadius : _combat.UnarmedSweepRadius):0.000} m"); return; }
                if (!float.TryParse(ctx.Args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) || !(r > 0f) || r > 2f)
                { ctx.Error("Radius must be a number of metres between 0 and 2."); return; }
                if (armed) _combat.SweepRadius = r; else _combat.UnarmedSweepRadius = r;
                ctx.Success($"sweepradius {ctx.Args[0]}: {r:0.000} m");
            });
    }

    private static readonly QueryDescription Scramblers = new QueryDescription().WithAll<CombatMovementComponent, ScrambleStateComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        if (Input.IsKeyPressedRaw(Key.F10) && !Input.IsKeyboardCapturedByUi)
            Layers ^= DebugOverlayLayers.Colliders;
        if (Input.IsKeyPressedRaw(Key.F9) && !Input.IsKeyboardCapturedByUi)
            Layers ^= DebugOverlayLayers.Foliage;

        bool anyScrambling = false;
        Core.World.Query(in Scramblers, (ref CombatMovementComponent m) =>
        {
            if (m.Mode == MovementMode.Scramble) anyScrambling = true;
        });

        if (Layers == DebugOverlayLayers.None && !anyScrambling)
        {
            DrawClick();
            if (_canvas.IsAlive()) OverlayPen.Clear(_canvas);
            return;
        }
        if (!_canvas.IsAlive())
        {
            _canvas = Proto.SpawnWidget(CanvasWidget, layer: 4);
            if (!_canvas.IsAlive()) return;
        }

        Pen.Begin(this, _canvas);
        if (anyScrambling || (Layers & DebugOverlayLayers.Ik) != 0) DrawScrambleOverlay();
        if (Layers == DebugOverlayLayers.None) return;

        DrawClick();

        if ((Layers & DebugOverlayLayers.Lanes) != 0) DrawLanes();
        if ((Layers & (DebugOverlayLayers.Skeleton | DebugOverlayLayers.Ik | DebugOverlayLayers.Firearm)) != 0) DrawRigs();
        if ((Layers & DebugOverlayLayers.Aim) != 0) DrawAims();
        if ((Layers & DebugOverlayLayers.Trajectory) != 0) DrawTrajectories();
        if ((Layers & DebugOverlayLayers.Sweeps) != 0) DrawSweeps();
        if ((Layers & DebugOverlayLayers.Springs) != 0) DrawSprings(); else _springTrails.Clear();
        if ((Layers & DebugOverlayLayers.Strikes) != 0) DrawStrikeTargets();
        if ((Layers & DebugOverlayLayers.Blades) != 0) DrawBlades();
        if ((Layers & DebugOverlayLayers.Sound) != 0) _soundOverlay.Draw(Pen);
        if ((Layers & DebugOverlayLayers.Com) != 0) DrawCom();
        if ((Layers & DebugOverlayLayers.Recovery) != 0) DrawRecovery();
        if ((Layers & DebugOverlayLayers.Recoil) != 0) DrawRecoil();
        if ((Layers & DebugOverlayLayers.Anim) != 0) DrawAnim();
        if ((Layers & DebugOverlayLayers.Colliders) != 0) DrawColliders();
        if ((Layers & DebugOverlayLayers.Foliage) != 0) DrawFoliageBones();
    }

    private void DrawFoliageBones()
    {
        var eye = RenderFrameContext.Eye;
        Vector4 trunkCol = new(0.25f, 1.0f, 0.35f, 0.95f);
        Vector4 branchCol = new(1.0f, 0.88f, 0.20f, 0.95f);
        Vector4 twigCol = new(0.25f, 0.90f, 1.0f, 0.85f);
        Vector4 rootCol = new(1.0f, 0.52f, 0.18f, 0.90f);
        Vector4 pivotCol = new(1.0f, 0.25f, 0.65f, 0.95f);

        _foliage.VisitNearbyPlantBones(eye, 36.0, (bones, pos, rot, scale, windStrength, shelter, time) =>
        {
            float gust = (0.72f + 0.28f * MathF.Sin(time * 0.65f + (float)(pos.X * 0.08 + pos.Z * 0.08))) * shelter;
            float amp = MathF.Max(0.04f, windStrength) * gust;
            Vector3 windDir = new(0.84f, 0f, 0.54f);
            Vector3 windSide = new(-0.54f, 0f, 0.84f);

            Vector3D<double> SwayLocal(Vector3 p, Vector3 pivot, float flex, float phase)
            {
                float h = MathF.Max(0f, p.Y);
                float trunkBend = MathF.Pow(h * 0.14f, 1.6f) * amp * MathF.Sin(time * 1.15f + (float)(pos.X * 0.11));
                Vector3 disp = windDir * trunkBend + windSide * (trunkBend * 0.35f * MathF.Cos(time * 0.82f + (float)(pos.Z * 0.09)));
                if (flex > 0.01f)
                {
                    Vector3 rel = p - pivot;
                    float dist = rel.Length();
                    float bWave = MathF.Sin(time * 2.4f + phase * MathF.Tau) * amp * flex * dist * 0.16f;
                    disp += windDir * bWave + Vector3.UnitY * (-MathF.Abs(bWave) * 0.22f);
                }
                return pos + Vector3.Transform((p + disp) * scale, rot).ToDouble();
            }

            for (int i = 0; i < bones.Length; i++)
            {
                var b = bones[i];
                var a = SwayLocal(b.Start, b.Pivot, b.BranchFlex, b.Phase);
                var c = SwayLocal(b.End, b.Pivot, b.BranchFlex, b.Phase);
                var col = b.Depth switch { 0 => trunkCol, 1 => branchCol, 2 => twigCol, _ => rootCol };
                Pen.Line(a, c, col, b.Depth == 0 ? 3.2f : (b.Depth == 1 ? 2.2f : 1.5f));
                if (b.Depth == 1 && (b.Start - b.Pivot).LengthSquared() < 0.01f)
                    Pen.Point(a, pivotCol, 7f);
            }
        });
    }

    /// <summary>
    /// Draws the unified mass-weighted Center of Mass (<see cref="BodyCenterOfMass"/>), vertical plumb line to ground,
    /// foot support base, CoM velocity vector, and local-player gravity/CoM readout.
    /// </summary>
    private void DrawCom()
    {
        var comGold = new Vector4(1.0f, 0.86f, 0.18f, 1.0f);
        var velCyan = new Vector4(0.25f, 0.92f, 1.0f, 0.95f);
        var okGreen = new Vector4(0.30f, 1.0f, 0.48f, 0.95f);
        var warnRed = new Vector4(1.0f, 0.30f, 0.25f, 0.95f);

        string localLine1 = string.Empty, localLine2 = string.Empty;
        _entities.Clear();
        Core.World.Query(in Movers, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var t = e.Get<TransformComponent>();
            var move = e.Get<CombatMovementComponent>();
            Vector3 up = CombatMovementSystem.UpOf(e);
            var (side, along) = Upright.Floor(up);
            var profile = BodyCenterOfMass.ResolveProfile(e, Proto);

            Vector3 comOffset;
            float comH;
            if (BodyCenterOfMass.TryComputeFromWorldSkeleton(e, profile, out var worldOff, out _))
            {
                comOffset = worldOff;
                comH = Vector3.Dot(worldOff, up);
            }
            else
            {
                comH = BodyCenterOfMass.PostureHeightEstimate(in move);
                comOffset = up * comH;
            }

            Vector3D<double> comW = t.Position + comOffset.ToDouble();
            Vector3D<double> plumbFoot = comW - (up * MathF.Max(0.05f, comH)).ToDouble();

            // Support base from actual foot bones when available
            _boneMap.Clear();
            SkeletonHierarchy.BuildBoneNameMap(e, _boneMap);
            Vector3D<double> supportCenter = t.Position;
            float supportRadius = 0.24f;
            if (_boneMap.TryGetValue("foot.L", out var fL) && _boneMap.TryGetValue("foot.R", out var fR)
                && SkeletonHierarchy.IsAlive(fL) && SkeletonHierarchy.IsAlive(fR))
            {
                var pL = fL.Get<TransformComponent>().WorldMatrix.GetTranslation();
                var pR = fR.Get<TransformComponent>().WorldMatrix.GetTranslation();
                supportCenter = (pL + pR) * 0.5;
                supportRadius = MathF.Max(0.18f, (float)((pL - pR).Length * 0.5) + 0.10f);
                Pen.Line(pL, pR, okGreen with { W = 0.7f }, 2f);
                Pen.Point(pL, okGreen, 6f);
                Pen.Point(pR, okGreen, 6f);
            }

            Vector3 leanVec = (plumbFoot - supportCenter).ToFloat();
            leanVec -= up * Vector3.Dot(leanVec, up);
            float leanDist = leanVec.Length();
            bool balanced = leanDist <= supportRadius;
            var ringCol = balanced ? okGreen : warnRed;

            // Draw CoM 3D cross + dot, plumb line, support circle & velocity arrow
            const double r = 0.08;
            Pen.Line(comW - (side * (float)r).ToDouble(), comW + (side * (float)r).ToDouble(), comGold, 2.2f);
            Pen.Line(comW - (along * (float)r).ToDouble(), comW + (along * (float)r).ToDouble(), comGold, 2.2f);
            Pen.Line(comW - (up * (float)r).ToDouble(), comW + (up * (float)r).ToDouble(), comGold, 2.2f);
            Pen.Point(comW, comGold, 10f);
            Pen.Line(comW, plumbFoot, ringCol, 1.8f);
            Pen.Point(plumbFoot, ringCol, 7f);
            Pen.Circle(supportCenter + (up * 0.02f).ToDouble(), side, along, supportRadius, ringCol with { W = 0.65f }, 24, 1.5f);

            if (move.Velocity.LengthSquared() > 0.01f)
                Pen.Arrow(comW, comW + (move.Velocity * 0.28f).ToDouble(), velCyan, 2.4f);

            if (move.PlayerControlled)
            {
                float g = BodyCenterOfMass.GravityOf(e);
                float gScale = BodyCenterOfMass.GravityVelocityScale(g);
                localLine1 = $"[CoM] H:{comH:0.00}m | Lean:{leanDist * 100f:0.0}cm/{supportRadius * 100f:0}cm ({(balanced ? "BALANCED" : "TIPPING")})";
                localLine2 = $"Vel:{move.Velocity.Length():0.00}m/s | Mode:{move.Mode} | g:{g:0.00}m/s2 ({gScale:0.00}x)";
            }
        }
        if (localLine1.Length > 0) ShowTelemetryHud("Overlay: Unified CoM", localLine1, localLine2);
    }

    /// <summary>
    /// Draws the unified Fall/Get-Up recovery phase (<see cref="FallRecoveryPhase"/>) halo, AirborneHold / HeldDown
    /// flags, ground clearance probe, and standing strength readout.
    /// </summary>
    private void DrawRecovery()
    {
        string localLine1 = string.Empty, localLine2 = string.Empty;
        _entities.Clear();
        Core.World.Query(in Reactors, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var rx = e.Get<HitReactionComponent>();
            var t = e.Get<TransformComponent>();
            Vector3 up = CombatMovementSystem.UpOf(e);
            var (side, along) = Upright.Floor(up);

            Vector4 col = rx.RecoveryPhase switch
            {
                FallRecoveryPhase.Standing     => new Vector4(0.32f, 0.92f, 0.48f, 0.65f),
                FallRecoveryPhase.Stumbling    => new Vector4(1.0f, 0.88f, 0.22f, 0.95f),
                FallRecoveryPhase.AirborneFall => new Vector4(0.95f, 0.30f, 1.0f, 1.0f),
                FallRecoveryPhase.GroundedDown => new Vector4(1.0f, 0.52f, 0.18f, 0.95f),
                FallRecoveryPhase.Righting     => new Vector4(0.22f, 0.92f, 1.0f, 1.0f),
                FallRecoveryPhase.Struggling   => new Vector4(1.0f, 0.22f, 0.22f, 1.0f),
                FallRecoveryPhase.Rising       => new Vector4(0.55f, 1.0f, 0.32f, 1.0f),
                _ => SkeletonColor
            };

            Vector3D<double> center = t.Position + (up * 0.65f).ToDouble();
            Pen.Circle(center, side, along, 0.38f, col, 24, rx.RecoveryPhase == FallRecoveryPhase.Standing ? 1.4f : 2.8f);
            if (rx.AirborneHold) Pen.Arrow(center, center + (up * 0.55f).ToDouble(), new Vector4(0.95f, 0.30f, 1.0f, 1f), 2.5f);
            if (rx.HeldDown) Pen.Line(center - (side * 0.35f).ToDouble(), center + (side * 0.35f).ToDouble(), SweepHitColor, 3.0f);

            if (e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().PlayerControlled)
            {
                float g = BodyCenterOfMass.GravityOf(e);
                float gScale = BodyCenterOfMass.GravityVelocityScale(g);
                float strength = GetUpSystem.StandingStrength(e);
                localLine1 = $"[Recovery] Phase:{rx.RecoveryPhase} | Down:{rx.DownTime:0.00}s | Still:{rx.StillTime:0.00}/{rx.GetUpDelay:0.00}s";
                localLine2 = $"Strength:{strength:0.00} | AirHold:{rx.AirborneHold} | HeldDown:{rx.HeldDown} | gScale:{gScale:0.00}x";
            }
        }
        if (localLine1.Length > 0 && (Layers & DebugOverlayLayers.Com) == 0)
            ShowTelemetryHud("Overlay: Fall / Get-Up Recovery", localLine1, localLine2);
    }

    /// <summary>
    /// Draws live firearm recoil &amp; mass/inertia handling: bore-over-grip lever arm, live pitch/yaw/roll &amp; linear
    /// kick displacement vectors, and local-player mass &amp; one-handed/two-handed readout.
    /// </summary>
    private void DrawRecoil()
    {
        var boreCol = new Vector4(1.0f, 0.85f, 0.22f, 0.95f);
        var kickCol = new Vector4(1.0f, 0.25f, 0.85f, 1.0f);
        var riseCol = new Vector4(1.0f, 0.45f, 0.15f, 1.0f);

        string localLine1 = string.Empty, localLine2 = string.Empty;
        _entities.Clear();
        Core.World.Query(in FirearmViewers, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var f = e.Get<FirearmComponent>();
            var v = e.Get<FirearmViewComponent>();
            if (!f.Drawn) continue;

            // Bore-over-grip lever arm & live muzzle direction
            Pen.Line(v.GripPosition, v.MuzzlePosition, boreCol, 2.2f);
            Pen.Point(v.GripPosition, boreCol, 7f);
            Pen.Point(v.MuzzlePosition, riseCol, 7f);

            // Amplify live recoil kick vector so impulse/settling is immediately visible in real time
            Vector3 worldKick = Vector3.Transform(v.KickOffset, v.GripRotation);
            if (worldKick.LengthSquared() > 1e-6f)
                Pen.Arrow(v.GripPosition, v.GripPosition + (worldKick * 6.0f).ToDouble(), kickCol, 3.0f);

            // Muzzle rise & yaw deflection indicator at muzzle
            Vector3 gunUp = Vector3.Transform(Vector3.UnitY, v.GripRotation);
            Vector3 gunRight = Vector3.Transform(Vector3.UnitX, v.GripRotation);
            Vector3 angularTip = gunUp * (v.Rise * 0.45f) + gunRight * (v.YawKick * 0.45f);
            if (angularTip.LengthSquared() > 1e-6f)
                Pen.Arrow(v.MuzzlePosition, v.MuzzlePosition + angularTip.ToDouble(), riseCol, 2.6f);

            if (e.Has<CombatMovementComponent>() && e.Get<CombatMovementComponent>().PlayerControlled)
            {
                var def = FirearmSystem.DefinitionFor(e, Proto);
                var combatWeapon = v.Item.IsAlive() && v.Item.Has<WeaponItemComponent>()
                    ? Proto.TryIndex<CombatWeaponPrototype>(v.Item.Get<WeaponItemComponent>().Weapon)
                    : null;
                var mass = FirearmRecoilModel.ResolveMass(def, combatWeapon);
                bool twoHanded = v.Reached >= 0.85f && v.Close <= 0.5f;
                const float rad2Deg = 180f / MathF.PI;
                localLine1 = $"[Recoil] {def?.ID ?? "Firearm"} | Mass:{mass.MassKg:0.0}kg | {(twoHanded ? "2H" : "1H (HIGH RECOIL)")}";
                localLine2 = $"Rise:{v.Rise * rad2Deg:+0.0;-0.0;0.0}deg Yaw:{v.YawKick * rad2Deg:+0.0;-0.0;0.0}deg Roll:{v.RollKick * rad2Deg:+0.0;-0.0;0.0}deg | Kick:{v.KickOffset.Length() * 100f:0.0}cm";
            }
        }
        if (localLine1.Length > 0 && (Layers & (DebugOverlayLayers.Com | DebugOverlayLayers.Recovery)) == 0)
            ShowTelemetryHud("Overlay: Firearm Recoil & Mass", localLine1, localLine2);
    }

    private void ShowTelemetryHud(string title, string line1, string line2)
    {
        if ((Layers & DebugOverlayLayers.Click) != 0) return;
        if (!_contactPanel.IsAlive()) _contactPanel = Proto.SpawnWidget("DebugClickPanel", layer: 4);
        if (!_contactPanel.IsAlive()) return;
        _contactPanel.Get<WidgetComponent>().Visible = true;
        void Row(string name, string value)
        {
            var row = Proto.FindWidget(_contactPanel, name);
            if (row.IsAlive()) row.Get<WidgetTextComponent>().Text = value;
        }
        Row("Input", title);
        Row("Hover", line1);
        Row("Last", line2);
    }

    private void DrawScrambleOverlay()
    {
        var handLCol = new Vector4(0.15f, 0.95f, 1.0f, 1.0f);
        var handRCol = new Vector4(0.25f, 0.55f, 1.0f, 1.0f);
        var footLCol = new Vector4(0.25f, 1.0f, 0.45f, 1.0f);
        var footRCol = new Vector4(1.0f, 0.92f, 0.20f, 1.0f);
        var stepCol  = new Vector4(1.0f, 0.48f, 0.10f, 1.0f);
        var normCol  = new Vector4(1.0f, 1.0f, 1.0f, 0.90f);

        Core.World.Query(in Scramblers, (Entity e, ref CombatMovementComponent move, ref ScrambleStateComponent st, ref TransformComponent t) =>
        {
            if (move.Mode != MovementMode.Scramble) return;
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            Vector3 right = Vector3.Transform(Vector3.UnitX, t.Rotation);
            Vector3D<double> chest = t.Position + (up * 1.05f).ToDouble();
            Vector3D<double> hips = t.Position + (up * 0.55f).ToDouble();

            // WallNormal arrow + torso clearance ring
            if (move.WallNormal.LengthSquared() > 1e-4f)
                Pen.Line(chest, chest + (Vector3.Normalize(move.WallNormal) * 0.65f).ToDouble(), normCol, 2.5f);
            Pen.Circle(chest, right, Vector3.Transform(Vector3.UnitZ, t.Rotation), ScrambleMovementSystem.ScrambleTorsoRadius, new Vector4(1f, 1f, 1f, 0.35f), 20);

            void DrawHold(in ScrambleHold h, Vector3D<double> socket, Vector4 col, bool stepping)
            {
                if (!h.Valid) return;
                Vector4 c = stepping ? stepCol : col;
                Pen.Line(socket, h.WorldPoint, c, stepping ? 2.5f : 1.8f);
                Pen.Point(h.WorldPoint, c, stepping ? 11f : 9f);
                Pen.Line(h.WorldPoint, h.WorldPoint + (h.Normal * 0.22f).ToDouble(), normCol, 1.5f);
                if (h.StepProgress < 0.999f)
                {
                    Pen.Line(h.PrevWorldPoint, h.WorldPoint, stepCol, 2.0f);
                    float u = Math.Clamp(h.StepProgress, 0f, 1f);
                    float lift = MathF.Sin(u * MathF.PI) * 0.14f;
                    var cur = Vector3D.Lerp(h.PrevWorldPoint, h.WorldPoint, u) + (h.Normal * lift).ToDouble();
                    Pen.Point(cur, stepCol, 10f);
                }
            }

            DrawHold(in st.HandL, chest - (right * 0.22f).ToDouble(), handLCol, st.ActiveStepLimb == 0);
            DrawHold(in st.HandR, chest + (right * 0.22f).ToDouble(), handRCol, st.ActiveStepLimb == 1);
            DrawHold(in st.FootL, hips  - (right * 0.18f).ToDouble(), footLCol, st.ActiveStepLimb == 2);
            DrawHold(in st.FootR, hips  + (right * 0.18f).ToDouble(), footRCol, st.ActiveStepLimb == 3);
        });
    }

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<CombatActionComponent, TransformComponent>();
    private static readonly Vector4 StrikeTargetColor = new(1f, 0.1f, 0.6f, 1f);

    /// <summary>Where each fighter is trying to hit: a dot and cross at the aimed spot (brighter as the aim settles), with a
    /// line back to the attacker's chest height origin.</summary>
    private static readonly Vector4 BladeColor = new(0.3f, 0.9f, 1f, 0.9f);
    private static readonly Vector4 BladeCrossColor = new(1f, 0.2f, 0.2f, 1f);

    /// <summary>Every fighter's blade as a capsule; red where it crosses another fighter's blade (what the contact test uses).</summary>
    private void DrawBlades()
    {
        _entities.Clear();
        Core.World.Query(in Fighters, (Entity e) => _entities.Add(e));
        var segs = new List<(Entity E, Vector3 A, Vector3 B, float R)>();
        foreach (var e in _entities)
            if (SkeletonHierarchy.IsAlive(e) && _blades.TryBladeSegment(e, out var g, out var tip, out float r, out _)) segs.Add((e, g.ToFloat(), tip.ToFloat(), r));
        for (int i = 0; i < segs.Count; i++)
        {
            var (e, a, b, r) = segs[i];
            bool crossing = false;
            for (int j = 0; j < segs.Count && !crossing; j++)
            {
                if (j == i) continue;
                Asswipe.Shared.Combat.BlockMath.ClosestPoints(a, b, segs[j].A, segs[j].B, out var p, out var q);
                crossing = (p - q).Length() <= r + segs[j].R;
            }
            var color = crossing ? BladeCrossColor : BladeColor;
            Vector3 dir = b - a;
            dir = dir.LengthSquared() > 1e-8f ? Vector3.Normalize(dir) : Vector3.UnitY;
            Vector3 u = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX));
            Vector3 v = Vector3.Cross(dir, u);
            Pen.Circle(a.ToDouble(), u, v, r, color, 12, 1.5f);
            Pen.Circle(b.ToDouble(), u, v, r, color, 12, 1.5f);
            Pen.Line(a.ToDouble(), b.ToDouble(), color, 2.5f);
            foreach (var side in new[] { u, -u, v, -v }) Pen.Line((a + side * r).ToDouble(), (b + side * r).ToDouble(), color, 1.5f);
            Pen.Point(a.ToDouble(), color, 8f);
        }
    }

    private void DrawStrikeTargets()
    {
        _entities.Clear();
        Core.World.Query(in Fighters, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var a = e.Get<CombatActionComponent>();
            if (a.AimBone == null || a.AimWeight <= 0f) continue;
            var point = a.AimVital;
            var color = StrikeTargetColor with { W = 0.35f + 0.65f * Math.Clamp(a.AimWeight, 0f, 1f) };
            const double r = 0.06;
            Pen.Line(point - new Vector3D<double>(r, 0, 0), point + new Vector3D<double>(r, 0, 0), color, 2f);
            Pen.Line(point - new Vector3D<double>(0, r, 0), point + new Vector3D<double>(0, r, 0), color, 2f);
            Pen.Line(point - new Vector3D<double>(0, 0, r), point + new Vector3D<double>(0, 0, r), color, 2f);
            Pen.Point(point, color, 10f);
            Pen.Line(CombatMovementSystem.Above(e, 1.2f), point, color with { W = color.W * 0.4f }, 1f);
        }
    }

    /// <summary>Each recent limb sweep as a capsule: end rings and the four side lines, fading with age; red when it hit.</summary>
    private void DrawSweeps()
    {
        float now = _combat.SweepClock;
        foreach (var sw in _combat.RecentSweeps)
        {
            float age = now - sw.Time;
            if (age < 0f || age > SweepLife) continue;
            float fade = 1f - age / SweepLife;
            var color = (sw.Hit ? SweepHitColor : SweepMissColor) with { W = 0.25f + 0.75f * fade };
            Vector3 axis = (sw.To - sw.From).ToFloat();
            float len = axis.Length();
            Vector3 dir = len > 1e-4f ? axis / len : Vector3.UnitZ;
            Vector3 u = Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX);
            u = Vector3.Normalize(u);
            Vector3 v = Vector3.Cross(dir, u);
            Pen.Circle(sw.From, u, v, sw.Radius, color, 12, 1.5f);
            Pen.Circle(sw.To, u, v, sw.Radius, color, 12, 1.5f);
            Pen.Line(sw.From, sw.To, color, 2.5f);
            foreach (var side in new[] { u, -u, v, -v })
                Pen.Line(sw.From + (side * sw.Radius).ToDouble(), sw.To + (side * sw.Radius).ToDouble(), color, 1.5f);
            if (sw.Hit) Pen.Point(sw.To, color, 8f);
        }
    }

    /// <summary>
    /// The weapon springs of the parry system (<see cref="WeaponDynamicsSystem"/>): a knock moves the weapon off the line its pose
    /// holds, and the spring brings it home. Shown per hand: the pose's point (green: the guard's meet point while defending,
    /// else the hand), the spring's point (magenta, with a trail), the offset between them (red while the weapon is off its line,
    /// cyan once back on it) and an arrow for its velocity.
    /// </summary>
    private void DrawWeaponSprings()
    {
        _weaponDynamics.CopyActive(_weaponSprings);
        foreach (var (rig, left, offset, velocity, onLine) in _weaponSprings)
        {
            if (offset == Vector3.Zero) continue;
            Vector3D<double> anchor;
            if (rig.Has<CombatActionComponent>() && rig.Get<CombatActionComponent>() is { Defense: not AutoDefense.None } a
                && (a.DefendSide >= 0f) == left)
                anchor = a.DefendPoint - offset.ToDouble();
            else
            {
                _boneMap.Clear();
                SkeletonHierarchy.BuildBoneNameMap(rig, _boneMap);
                if (!_boneMap.TryGetValue(left ? "hand.L" : "hand.R", out var hand)) continue;
                anchor = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation();
            }
            var tip = anchor + offset.ToDouble();
            var key = (rig, WeaponTrailBase + (left ? 1 : 0));
            _trailSeen.Add(key);
            if (!_springTrails.TryGetValue(key, out var trail)) _springTrails[key] = trail = new Queue<Vector3D<double>>();
            trail.Enqueue(tip);
            while (trail.Count > Math.Max(2, SpringTrailLength)) trail.Dequeue();
            if (_trailBuffer.Length < trail.Count) _trailBuffer = new Vector3D<double>[trail.Count];
            int n = 0;
            foreach (var p in trail) _trailBuffer[n++] = p;
            Pen.Polyline(_trailBuffer.AsSpan(0, n), SpringTipColor with { W = 0.45f }, 1.5f);

            Pen.Line(anchor, tip, onLine ? LaneColor with { W = 0.95f } : SweepHitColor, 3f);
            Pen.Arrow(tip, tip + (velocity * 0.1f).ToDouble(), SweepMissColor, 2f);
            Pen.Point(anchor, SpringTargetColor, 8f);
            Pen.Point(tip, SpringTipColor, 8f);
        }
    }

    /// <summary>Each soft bone's spring: the pose's tip, the spring's tip, a line for the lag and a trail of where the tip has been.</summary>
    private void DrawSprings()
    {
        _trailSeen.Clear();
        foreach (var (rig, index, head, target, tip, speed) in _secondary.DebugSprings)
        {
            var key = (rig, index);
            _trailSeen.Add(key);
            if (!_springTrails.TryGetValue(key, out var trail)) _springTrails[key] = trail = new Queue<Vector3D<double>>();
            trail.Enqueue(tip.ToDouble());
            while (trail.Count > Math.Max(2, SpringTrailLength)) trail.Dequeue();
            if (_trailBuffer.Length < trail.Count) _trailBuffer = new Vector3D<double>[trail.Count];
            int n = 0;
            foreach (var p in trail) _trailBuffer[n++] = p;
            Pen.Polyline(_trailBuffer.AsSpan(0, n), SpringTipColor with { W = 0.45f }, 1.5f);

            Pen.Line(head.ToDouble(), tip.ToDouble(), SpringTipColor with { W = 0.6f }, 1.5f);
            Pen.Line(target.ToDouble(), tip.ToDouble(), Vector4.Lerp(SpringTargetColor, SweepHitColor, Math.Clamp(speed / 3f, 0f, 1f)), 2.5f);
            Pen.Point(target.ToDouble(), SpringTargetColor, 6f);
            Pen.Point(tip.ToDouble(), SpringTipColor, 6f);
        }
        DrawWeaponSprings();
        _trailKeys.Clear();
        foreach (var k in _springTrails.Keys) if (!_trailSeen.Contains(k)) _trailKeys.Add(k);
        foreach (var k in _trailKeys) _springTrails.Remove(k);
    }

    private void DrawRigs()
    {
        _entities.Clear();
        Core.World.Query(in Rigs, (Entity e) => _entities.Add(e));
        foreach (var rig in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;

            if ((Layers & DebugOverlayLayers.Firearm) != 0) DrawContacts(rig);
            if ((Layers & DebugOverlayLayers.Skeleton) != 0)
            {
                _bones.Clear();
                SkeletonHierarchy.CollectSubtree(rig, _bones, includeRoot: false, bonesOnly: true);
                foreach (var bone in _bones)
                {
                    if (!SkeletonHierarchy.TryGetParent(bone, out var parent) || !parent.Has<BoneComponent>()) continue;
                    Pen.Line(parent.Get<TransformComponent>().WorldMatrix.GetTranslation(), bone.Get<TransformComponent>().WorldMatrix.GetTranslation(), SkeletonColor, 2f);
                }
            }

            if ((Layers & DebugOverlayLayers.Ik) != 0 && rig.Has<FabrikChainSourceComponent>())
            {
                var chains = rig.Get<FabrikChainSourceComponent>().Chains;
                if (chains == null) continue;
                _boneMap.Clear();
                SkeletonHierarchy.BuildBoneNameMap(rig, _boneMap);
                foreach (var spec in chains)
                {
                    if (string.IsNullOrEmpty(spec.EndEffectorBone) || !_boneMap.TryGetValue(spec.EndEffectorBone, out var end)) continue;
                    if (spec.TargetPosition.LengthSquared < 1e-8) continue;
                    var from = end.Get<TransformComponent>().WorldMatrix.GetTranslation();
                    Pen.Line(from, spec.TargetPosition, IkColor, 1.5f);
                    Pen.Point(spec.TargetPosition, IkColor, 7f);
                    if (spec.HasTargetRotation)
                        Pen.Line(spec.TargetPosition, spec.TargetPosition + (Vector3.Transform(Vector3.UnitY, spec.TargetRotation) * 0.1f).ToDouble(), IkRotColor, 2f);
                }
            }
        }
    }

    private void DrawContacts(Entity rig)
    {
        if (!rig.Has<FabrikChainSourceComponent>() || rig.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;
        bool local = (Layers & DebugOverlayLayers.Click) == 0 && rig.Has<CombatMovementComponent>() &&
            rig.Get<CombatMovementComponent>().PlayerControlled;
        string contacts = "";
        foreach (var c in chains)
        {
            if (!c.Claimed || !(c.RigidGrip || c.ContactOffset.HasValue) || c.ResolvedEntities is not { Count: > 0 } links) continue;
            var end = links[^1];
            if (!SkeletonHierarchy.IsAlive(end)) continue;
            var at = SkeletonHierarchy.ComputeWorldMatrix(end).GetTranslation();
            if (c.TargetIsSocket)
                at += Vector3.Transform(c.ContactOffset ?? c.EffectorSocketPosition,
                    Asswipe.Systems.IK.FABRIKSolverSystem.ComputeWorldRotation(end)).ToDouble();
            if (local) contacts += $"{c.EndEffectorBone} {(at - c.TargetPosition).Length * 1000:0} mm   ";
            Pen.Point(c.TargetPosition, new Vector4(0, 1, 1, 1), 9f);
            Pen.Point(at, new Vector4(1, 1, 0, 1), 6f);
            Pen.Line(at, c.TargetPosition, SweepHitColor, 2f);
            if (c.GripPole is { } pole && links.Count >= 2)
                Pen.Line(SkeletonHierarchy.ComputeWorldMatrix(links[^2]).GetTranslation(), pole, new Vector4(1, 0, 1, 1), 2f);
        }
        void Row(string name, string value)
        {
            if (!local || !_contactPanel.IsAlive()) return;
            var row = Proto.FindWidget(_contactPanel, name);
            if (row.IsAlive()) row.Get<WidgetTextComponent>().Text = value;
        }
        if (local && contacts.Length > 0)
        {
            if (!_contactPanel.IsAlive()) _contactPanel = Proto.SpawnWidget("DebugClickPanel", layer: 4);
            if (_contactPanel.IsAlive()) _contactPanel.Get<WidgetComponent>().Visible = true;
            Row("Input", "Distance from requested contact");
            Row("Hover", contacts);
            Row("Last", "");
        }
        if (!rig.Has<FirearmViewComponent>()) return;
        var gun = rig.Get<FirearmViewComponent>();
        if (!gun.SocketAimed || gun.FollowHand || gun.Close > 0f || !rig.Has<AimComponent>() || !rig.Get<AimComponent>().OnSights) return;
        var error = MathF.Acos(Math.Clamp(Vector3.Dot(gun.SightDirection, gun.AimLine), -1f, 1f));
        Row("Last", $"Sight angle {error * 180f / MathF.PI:0.00} deg   Rear to eye target {(gun.SightPosition - gun.AimEye).Length * 100:0.0} cm");
        Pen.Line(gun.AimEye, gun.AimPoint, new Vector4(0, 1, 0, 1), 2f);
        Pen.Line(gun.SightPosition, gun.SightPosition + (gun.SightDirection * 5f).ToDouble(), SweepHitColor, 2f);
    }

    private void DrawAims()
    {
        _entities.Clear();
        Core.World.Query(in Aims, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            var aim = e.Get<AimComponent>();
            if (!aim.Initialized || aim.Direction.LengthSquared() < 0.5f) continue;
            var origin = aim.Origin;
            var end = aim.HasTarget ? aim.Target : origin + (aim.Direction * MathF.Max(1f, aim.TargetDistance)).ToDouble();
            Pen.Line(origin, end, AimColor, 2f);
            Pen.Point(end, AimColor, 7f);
        }
    }

    private void DrawLanes()
    {
        _laneZones.Clear();
        Core.World.Query(in Zones, (ref FreeRoamZoneComponent zone, ref TransformComponent t) => _laneZones.Add((t.Position.ToFloat(), t.Rotation, zone.HalfExtents)));
        Core.World.Query(in Tracks, (ref LaneTrackComponent track, ref TransformComponent t) =>
        {
            var frame = TrackFrame.From(t.Rotation, track);
            float half = track.HalfLength > 0f ? track.HalfLength : 30f;
            var origin = t.Position;
            for (int lane = 0; lane < track.LaneCount; lane++)
            {
                var c = origin + (frame.Across * frame.LaneOffset(lane) + frame.Up * 0.04f).ToDouble();
                Pen.Line(c - (frame.Along * half).ToDouble(), c + (frame.Along * half).ToDouble(), LaneColor, 1.5f);
            }
            if (track.HalfLength <= 0f) return;
            float width = track.LaneCount * track.LaneWidth * 0.5f;
            foreach (int end in new[] { -1, 1 })
            {
                var c = origin + (frame.Along * (half * end) + frame.Up * 0.04f).ToDouble();
                bool arena = LaneMath.ResolveEnd(track, origin.ToFloat(), t.Rotation, end, _laneZones) == LaneEndMode.Arena;
                Pen.Line(c - (frame.Across * width).ToDouble(), c + (frame.Across * width).ToDouble(), arena ? LaneArenaEndColor : LaneEndColor, 3f);
                if (arena) Pen.Arrow(c, c + (frame.Along * (end * 1.5f)).ToDouble(), LaneArenaEndColor, 2f);
            }
        });
        Core.World.Query(in Zones, (ref FreeRoamZoneComponent zone, ref TransformComponent t) =>
        {
            Vector3 c = t.Position.ToFloat();
            Vector3 h = zone.HalfExtents;
            var rot = t.Rotation;
            Vector3 Corner(float x, float z) => c + Vector3.Transform(new Vector3(x * h.X, -h.Y + 0.05f, z * h.Z), rot);
            Pen.Line(Corner(-1, -1).ToDouble(), Corner(1, -1).ToDouble(), ZoneColor, 2f);
            Pen.Line(Corner(1, -1).ToDouble(), Corner(1, 1).ToDouble(), ZoneColor, 2f);
            Pen.Line(Corner(1, 1).ToDouble(), Corner(-1, 1).ToDouble(), ZoneColor, 2f);
            Pen.Line(Corner(-1, 1).ToDouble(), Corner(-1, -1).ToDouble(), ZoneColor, 2f);
        });
    }

    private void DrawTrajectories()
    {
        _entities.Clear();
        Core.World.Query(in Movers, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
        {
            var move = e.Get<CombatMovementComponent>();
            if (move.Grounded || move.Mode == MovementMode.WallRun) continue;
            var pos = e.Get<TransformComponent>().Position;
            Vector3 up = Vector3.Transform(Vector3.UnitY, e.Get<TransformComponent>().Rotation);
            const float horizon = 1.6f;
            int n = _path.Length - 1;
            for (int i = 0; i <= n; i++)
            {
                float t = horizon * i / n;
                _path[i] = pos + (move.Velocity * t - up * (0.5f * move.Gravity * move.Weight * t * t)).ToDouble();
            }
            Pen.Polyline(_path, TrajectoryColor, 2f);
        }
    }

    private static readonly Vector4 AnimPinColor = new(0.25f, 1f, 0.35f, 0.98f);
    private static readonly Vector4 AnimSwingColor = new(1f, 0.65f, 0.2f, 0.95f);
    private static readonly Vector4 AnimLegLineColor = new(0.35f, 0.95f, 1f, 0.95f);
    private static readonly Vector4 AnimArmLineColor = new(1f, 0.45f, 0.95f, 0.95f);
    private static readonly Vector4 AnimRollAxisColor = new(0.95f, 0.25f, 1f, 0.98f);

    /// <summary>
    /// Procedural animation &amp; roll 3D overlay (`overlay anim`):
    /// draws live CoM + ground plumb + travel line, Hip->Knee->Foot alignment, world-pinned feet (green) vs swinging (orange),
    /// knee poles, Shoulder->Elbow->Hand bend lines, locked roll heading arrow, roll spin axis, and head-crown floor clearance.
    /// </summary>
    private void DrawAnim()
    {
        _entities.Clear();
        Core.World.Query(in Movers, (Entity e) => _entities.Add(e));
        foreach (var rig in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<SkeletonComponent>()) continue;
            var rootWorld = SkeletonHierarchy.ComputeWorldMatrix(rig);
            if (!SkeletonHierarchy.IsFinite(rootWorld)) continue;
            var rootPos = rootWorld.GetTranslation();
            var rootRot = rig.Get<TransformComponent>().Rotation;
            if (rootRot.LengthSquared() < 1e-8f) rootRot = Quaternion.Identity;
            rootRot = Quaternion.Normalize(rootRot);
            Vector3 up = Vector3.Transform(Vector3.UnitY, rootRot);
            Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rootRot);
            Vector3 left = Vector3.Transform(Vector3.UnitX, rootRot);

            var bones = SkeletonHierarchy.BoneMap(rig);
            Vector3D<double> BoneWorld(string name, out bool ok)
            {
                if (bones.TryGetValue(name, out var b) && SkeletonHierarchy.IsAlive(b))
                {
                    ok = true;
                    return SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation();
                }
                ok = false;
                return rootPos;
            }

            // 1. Travel centerline & forward direction arrow on the ground.
            Pen.Arrow(rootPos + (up * 0.02f).ToDouble(), rootPos + (fwd * 0.85f + up * 0.02f).ToDouble(), LaneArenaEndColor, 2f);

            // 2. Hip -> Knee -> Foot straight alignment lines & Shoulder -> Elbow -> Hand bend lines.
            foreach (var (hipN, kneeN, footN) in new[] { ("thigh.L", "shin.L", "foot.L"), ("thigh.R", "shin.R", "foot.R") })
            {
                var hp = BoneWorld(hipN, out bool hOk);
                var kp = BoneWorld(kneeN, out bool kOk);
                var fp = BoneWorld(footN, out bool fOk);
                if (hOk && kOk) Pen.Line(hp, kp, AnimLegLineColor, 2.5f);
                if (kOk && fOk) Pen.Line(kp, fp, AnimLegLineColor, 2.5f);
                // Vertical plumb line straight down from hip joint so you can immediately check straight hip-knee-foot alignment!
                if (hOk)
                {
                    float hAbove = Vector3.Dot((hp - rootPos).ToFloat(), up);
                    Pen.Line(hp, hp - (up * hAbove).ToDouble(), new Vector4(0.35f, 0.95f, 1f, 0.35f), 1.2f);
                }
            }
            foreach (var (shN, elN, haN) in new[] { ("upper_arm.L", "forearm.L", "hand.L"), ("upper_arm.R", "forearm.R", "hand.R") })
            {
                var sp = BoneWorld(shN, out bool sOk);
                var ep = BoneWorld(elN, out bool eOk);
                var hp = BoneWorld(haN, out bool hOk);
                if (sOk && eOk) Pen.Line(sp, ep, AnimArmLineColor, 2.5f);
                if (eOk && hOk) Pen.Line(ep, hp, AnimArmLineColor, 2.5f);
                if (eOk) Pen.Point(ep, AnimArmLineColor, 6f);
            }

            // 3. Telemetry snapshot: CoM plumb, pinned feet, knee poles, roll spin axis, heading, and head clearance!
            if (_procAnim.DebugSnapshots.TryGetValue(rig, out var snap))
            {
                var comWorld = rootPos + Vector3.Transform(snap.ComChar, rootRot).ToDouble();
                float comH = Vector3.Dot((comWorld - rootPos).ToFloat(), up);
                var comGround = comWorld - (up * comH).ToDouble();
                Pen.Point(comWorld, IkColor, 9f);
                Pen.Line(comWorld, comGround, IkColor, 2f);
                Pen.Circle(comGround + (up * 0.015f).ToDouble(), left, fwd, 0.07f, IkColor, 16);
                // Horizontal CoM offset from root origin (should stay centered on travel line when stopped!).
                Pen.Line(rootPos + (up * 0.02f).ToDouble(), comGround + (up * 0.02f).ToDouble(), AimColor, 2f);

                // Pinned stance feet (green ring) vs swinging feet (orange dot) + knee poles.
                if (snap.LeftFootTargetWorld != default)
                {
                    var col = snap.LeftFootPinned ? AnimPinColor : AnimSwingColor;
                    Pen.Point(snap.LeftFootTargetWorld, col, 8f);
                    if (snap.LeftFootPinned) Pen.Circle(snap.LeftFootTargetWorld, left, fwd, 0.09f, col, 16);
                    if (snap.LeftKneePoleWorld != default) Pen.Point(snap.LeftKneePoleWorld, SkeletonColor, 5f);
                }
                if (snap.RightFootTargetWorld != default)
                {
                    var col = snap.RightFootPinned ? AnimPinColor : AnimSwingColor;
                    Pen.Point(snap.RightFootTargetWorld, col, 8f);
                    if (snap.RightFootPinned) Pen.Circle(snap.RightFootTargetWorld, left, fwd, 0.09f, col, 16);
                    if (snap.RightKneePoleWorld != default) Pen.Point(snap.RightKneePoleWorld, SkeletonColor, 5f);
                }

                // Handstand planted hands (bright green rings on the ground + support base line between palms!)
                if (snap.Handstanding)
                {
                    var hCol = snap.HandsPlanted ? AnimPinColor : AnimSwingColor;
                    if (snap.LeftHandTargetWorld != default)
                    {
                        Pen.Point(snap.LeftHandTargetWorld, hCol, 9f);
                        if (snap.HandsPlanted) Pen.Circle(snap.LeftHandTargetWorld, left, fwd, 0.09f, hCol, 16);
                    }
                    if (snap.RightHandTargetWorld != default)
                    {
                        Pen.Point(snap.RightHandTargetWorld, hCol, 9f);
                        if (snap.HandsPlanted) Pen.Circle(snap.RightHandTargetWorld, left, fwd, 0.09f, hCol, 16);
                    }
                    if (snap.HandsPlanted && snap.LeftHandTargetWorld != default && snap.RightHandTargetWorld != default)
                        Pen.Line(snap.LeftHandTargetWorld, snap.RightHandTargetWorld, AnimPinColor, 2.5f);
                }

                // Roll geometry: locked heading arrow, spin axis through CoM, and head-crown floor clearance ring!
                if (snap.Rolling)
                {
                    Vector3 rollDirChar = new(MathF.Sin(snap.RollHeadingRad), 0f, MathF.Cos(snap.RollHeadingRad));
                    Vector3 rollDirWorld = Vector3.Transform(rollDirChar, rootRot);
                    Vector3 spinAxisWorld = Vector3.Transform(snap.RollSpinAxisChar, rootRot);
                    Pen.Arrow(rootPos + (up * 0.04f).ToDouble(), rootPos + (rollDirWorld * 1.15f + up * 0.04f).ToDouble(), AnimPinColor, 3f);
                    Pen.Line(comWorld - (spinAxisWorld * 0.55f).ToDouble(), comWorld + (spinAxisWorld * 0.55f).ToDouble(), AnimRollAxisColor, 3f);

                    var headW = BoneWorld("head", out bool headOk);
                    if (headOk)
                    {
                        var headCol = snap.HeadClearance >= 0.025f ? AnimPinColor : AimColor;
                        Pen.Circle(headW, left, fwd, 0.12f, headCol, 20);
                        Pen.Line(headW, headW - (up * MathF.Max(0f, snap.HeadClearance)).ToDouble(), headCol, 2f);
                    }
                }
            }
        }
    }

    private static readonly Vector4 StaticBoxColor     = new(0.20f, 0.90f, 1.00f, 0.85f);
    private static readonly Vector4 StaticCapsuleColor = new(0.30f, 1.00f, 0.42f, 0.92f);
    private static readonly Vector4 StaticRockColor    = new(1.00f, 0.58f, 0.14f, 0.95f);
    private static readonly Vector4 DynamicBodyColor   = new(1.00f, 0.30f, 0.88f, 0.90f);
    private static readonly Vector4 KinematicBodyColor = new(1.00f, 0.92f, 0.20f, 0.90f);

    /// <summary>
    /// Draws live Bepu physics static &amp; dynamic collision wireframes within 45 m of the camera (toggle via F10 or
    /// <c>overlay colliders</c>). Skips huge terrain patch meshes (&gt; 512 tris) so props, tree trunks, boulders, and
    /// characters remain crystal clear.
    /// </summary>
    private void DrawColliders()
    {
        var sim = _physics?.Simulation;
        if (sim == null) return;
        var places = _physics.Places;
        var eye = RenderFrameContext.Eye;
        const double maxDistSq = 45.0 * 45.0;

        // 1. Static colliders (world boxes, tree trunk capsules, rock spheres/hulls/small meshes)
        var statics = sim.Statics;
        for (int i = 0; i < statics.Count; i++)
        {
            var handle = statics.IndexToHandle[i];
            var sRef = statics.GetStaticReference(handle);
            var pose = sRef.Pose;
            var worldPos = places.Out(pose.Position);
            if ((worldPos - eye).LengthSquared > maxDistSq) continue;
            DrawBepuShape(sim.Shapes, sRef.Shape, worldPos, pose.Orientation, isStatic: true, isKinematic: false);
        }

        // 2. Dynamic & kinematic rigid bodies (characters, props, ragdoll limbs)
        var sets = sim.Bodies.Sets;
        for (int s = 0; s < sets.Length; s++)
        {
            ref var set = ref sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                var handle = set.IndexToHandle[i];
                var bRef = sim.Bodies.GetBodyReference(handle);
                var pose = bRef.Pose;
                var worldPos = places.Out(pose.Position);
                if ((worldPos - eye).LengthSquared > maxDistSq) continue;
                bool kinematic = bRef.LocalInertia.InverseMass <= 0f;
                DrawBepuShape(sim.Shapes, bRef.Collidable.Shape, worldPos, pose.Orientation, isStatic: false, isKinematic: kinematic);
            }
        }
    }

    private void DrawBepuShape(Shapes shapes, TypedIndex shapeIdx, in Vector3D<double> pos, Quaternion rot, bool isStatic, bool isKinematic)
    {
        if (!shapeIdx.Exists) return;
        int type = shapeIdx.Type;

        if (type == Box.Id)
        {
            ref readonly var b = ref shapes.GetShape<Box>(shapeIdx.Index);
            var col = isStatic ? StaticBoxColor : (isKinematic ? KinematicBodyColor : DynamicBodyColor);
            DrawWireBox(pos, rot, new Vector3(b.HalfWidth, b.HalfHeight, b.HalfLength), col);
        }
        else if (type == Sphere.Id)
        {
            ref readonly var sp = ref shapes.GetShape<Sphere>(shapeIdx.Index);
            var col = isStatic ? StaticRockColor : (isKinematic ? KinematicBodyColor : DynamicBodyColor);
            DrawWireSphere(pos, rot, sp.Radius, col);
        }
        else if (type == Capsule.Id)
        {
            ref readonly var c = ref shapes.GetShape<Capsule>(shapeIdx.Index);
            var col = isStatic ? StaticCapsuleColor : (isKinematic ? KinematicBodyColor : DynamicBodyColor);
            DrawWireCapsule(pos, rot, c.Radius, c.HalfLength, col);
        }
        else if (type == Cylinder.Id)
        {
            ref readonly var cy = ref shapes.GetShape<Cylinder>(shapeIdx.Index);
            var col = isStatic ? StaticCapsuleColor : (isKinematic ? KinematicBodyColor : DynamicBodyColor);
            DrawWireCylinder(pos, rot, cy.Radius, cy.HalfLength, col);
        }
        else if (type == ConvexHull.Id)
        {
            ref readonly var h = ref shapes.GetShape<ConvexHull>(shapeIdx.Index);
            var col = isStatic ? StaticRockColor : (isKinematic ? KinematicBodyColor : DynamicBodyColor);
            DrawWireConvexHull(in h, pos, rot, col);
        }
        else if (type == Mesh.Id)
        {
            ref readonly var m = ref shapes.GetShape<Mesh>(shapeIdx.Index);
            // Skip giant planet terrain patches (2048 tris) so prop/rock meshes stay readable!
            if (m.Triangles.Length > 512) return;
            var col = isStatic ? StaticRockColor : DynamicBodyColor;
            var scale = m.Scale;
            for (int t = 0; t < m.Triangles.Length; t++)
            {
                ref readonly var tri = ref m.Triangles[t];
                var a = pos + Vector3.Transform(tri.A * scale, rot).ToDouble();
                var b = pos + Vector3.Transform(tri.B * scale, rot).ToDouble();
                var c = pos + Vector3.Transform(tri.C * scale, rot).ToDouble();
                Pen.Line(a, b, col, 1.5f);
                Pen.Line(b, c, col, 1.5f);
                Pen.Line(c, a, col, 1.5f);
            }
        }
        else if (type == Compound.Id)
        {
            ref readonly var comp = ref shapes.GetShape<Compound>(shapeIdx.Index);
            for (int i = 0; i < comp.Children.Length; i++)
            {
                ref readonly var ch = ref comp.Children[i];
                var chPos = pos + Vector3.Transform(ch.LocalPose.Position, rot).ToDouble();
                var chRot = Quaternion.Normalize(rot * ch.LocalPose.Orientation);
                DrawBepuShape(shapes, ch.ShapeIndex, chPos, chRot, isStatic, isKinematic);
            }
        }
        else if (type == BigCompound.Id)
        {
            ref readonly var comp = ref shapes.GetShape<BigCompound>(shapeIdx.Index);
            for (int i = 0; i < comp.Children.Length; i++)
            {
                ref readonly var ch = ref comp.Children[i];
                var chPos = pos + Vector3.Transform(ch.LocalPose.Position, rot).ToDouble();
                var chRot = Quaternion.Normalize(rot * ch.LocalPose.Orientation);
                DrawBepuShape(shapes, ch.ShapeIndex, chPos, chRot, isStatic, isKinematic);
            }
        }
    }

    private void DrawWireBox(in Vector3D<double> pos, Quaternion rot, Vector3 h, Vector4 col)
    {
        Span<Vector3D<double>> c = stackalloc Vector3D<double>[8];
        for (int i = 0; i < 8; i++)
        {
            var local = new Vector3((i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z);
            c[i] = pos + Vector3.Transform(local, rot).ToDouble();
        }
        Pen.Line(c[0], c[1], col, 1.6f); Pen.Line(c[2], c[3], col, 1.6f); Pen.Line(c[4], c[5], col, 1.6f); Pen.Line(c[6], c[7], col, 1.6f);
        Pen.Line(c[0], c[2], col, 1.6f); Pen.Line(c[1], c[3], col, 1.6f); Pen.Line(c[4], c[6], col, 1.6f); Pen.Line(c[5], c[7], col, 1.6f);
        Pen.Line(c[0], c[4], col, 1.6f); Pen.Line(c[1], c[5], col, 1.6f); Pen.Line(c[2], c[6], col, 1.6f); Pen.Line(c[3], c[7], col, 1.6f);
    }

    private void DrawWireSphere(in Vector3D<double> pos, Quaternion rot, float r, Vector4 col)
    {
        var ax = Vector3.Transform(Vector3.UnitX, rot);
        var ay = Vector3.Transform(Vector3.UnitY, rot);
        var az = Vector3.Transform(Vector3.UnitZ, rot);
        Pen.Circle(pos, ax, az, r, col, 20, 1.6f);
        Pen.Circle(pos, ax, ay, r, col, 20, 1.6f);
        Pen.Circle(pos, az, ay, r, col, 20, 1.6f);
    }

    private void DrawWireCapsule(in Vector3D<double> pos, Quaternion rot, float r, float halfLen, Vector4 col)
    {
        var ax = Vector3.Transform(Vector3.UnitX, rot);
        var ay = Vector3.Transform(Vector3.UnitY, rot);
        var az = Vector3.Transform(Vector3.UnitZ, rot);
        var top = pos + (ay * halfLen).ToDouble();
        var bot = pos - (ay * halfLen).ToDouble();
        Pen.Circle(top, ax, az, r, col, 16, 1.6f);
        Pen.Circle(bot, ax, az, r, col, 16, 1.6f);
        Pen.Circle(top, ax, ay, r, col, 10, 1.4f, 0f, MathF.PI);
        Pen.Circle(top, az, ay, r, col, 10, 1.4f, 0f, MathF.PI);
        Pen.Circle(bot, ax, -ay, r, col, 10, 1.4f, 0f, MathF.PI);
        Pen.Circle(bot, az, -ay, r, col, 10, 1.4f, 0f, MathF.PI);
        Pen.Line(bot + (ax * r).ToDouble(), top + (ax * r).ToDouble(), col, 1.6f);
        Pen.Line(bot - (ax * r).ToDouble(), top - (ax * r).ToDouble(), col, 1.6f);
        Pen.Line(bot + (az * r).ToDouble(), top + (az * r).ToDouble(), col, 1.6f);
        Pen.Line(bot - (az * r).ToDouble(), top - (az * r).ToDouble(), col, 1.6f);
    }

    private void DrawWireCylinder(in Vector3D<double> pos, Quaternion rot, float r, float halfLen, Vector4 col)
    {
        var ax = Vector3.Transform(Vector3.UnitX, rot);
        var ay = Vector3.Transform(Vector3.UnitY, rot);
        var az = Vector3.Transform(Vector3.UnitZ, rot);
        var top = pos + (ay * halfLen).ToDouble();
        var bot = pos - (ay * halfLen).ToDouble();
        Pen.Circle(top, ax, az, r, col, 16, 1.6f);
        Pen.Circle(bot, ax, az, r, col, 16, 1.6f);
        Pen.Line(bot + (ax * r).ToDouble(), top + (ax * r).ToDouble(), col, 1.6f);
        Pen.Line(bot - (ax * r).ToDouble(), top - (ax * r).ToDouble(), col, 1.6f);
        Pen.Line(bot + (az * r).ToDouble(), top + (az * r).ToDouble(), col, 1.6f);
        Pen.Line(bot - (az * r).ToDouble(), top - (az * r).ToDouble(), col, 1.6f);
    }

    private void DrawWireConvexHull(in ConvexHull hull, in Vector3D<double> pos, Quaternion rot, Vector4 col)
    {
        for (int f = 0; f < hull.FaceToVertexIndicesStart.Length; f++)
        {
            hull.GetVertexIndicesForFace(f, out var faceIndices);
            if (faceIndices.Length < 2) continue;
            hull.GetPoint(faceIndices[faceIndices.Length - 1], out var prevLocal);
            var prev = pos + Vector3.Transform(prevLocal, rot).ToDouble();
            for (int k = 0; k < faceIndices.Length; k++)
            {
                hull.GetPoint(faceIndices[k], out var curLocal);
                var cur = pos + Vector3.Transform(curLocal, rot).ToDouble();
                Pen.Line(prev, cur, col, 1.5f);
                prev = cur;
            }
        }
    }
}

