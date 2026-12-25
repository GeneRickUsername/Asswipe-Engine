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
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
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

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -10;

    public const string CanvasWidget = "DebugOverlayCanvas";

    public DebugOverlayLayers Layers;
    [Dependency] private WearSystem _wear = default!;
    [Dependency] private AltClickSystem _click = default!;
    private Entity _clickPanel = Entity.Null;
    public bool ClickPanelVisible => _clickPanel.IsAlive() && _clickPanel.Get<WidgetComponent>().Visible;

    private void DrawClick()
    {
        bool enabled = (Layers & DebugOverlayLayers.Click) != 0;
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
        if (_click.Feet is { } feet && _click.Radius > 0)
        {
            if (actor != Entity.Null && actor.Has<Asswipe.Shared.Components.Inventory.ArmorSocketsComponent>())
                foreach (var socket in actor.Get<Asswipe.Shared.Components.Inventory.ArmorSocketsComponent>().Sockets)
                    if (_wear.SocketPoint(actor, socket, out var center)) Pen.Point(center, SkeletonColor, 7f);
            Pen.Circle(feet, side, along, _click.Radius, LaneColor, 48);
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
    private static readonly QueryDescription Tracks = new QueryDescription().WithAll<LaneTrackComponent, TransformComponent>();
    private static readonly QueryDescription Zones = new QueryDescription().WithAll<FreeRoamZoneComponent, TransformComponent>();

    private readonly List<Entity> _entities = new();
    private readonly List<Entity> _bones = new();
    private readonly Dictionary<string, Entity> _boneMap = new(StringComparer.Ordinal);
    private readonly Vector3D<double>[] _path = new Vector3D<double>[33];

    public override void RegisterSystem()
    {
        RegisterSweepRadius();
        _console.Commands.Register("overlay", "overlay [skeleton|ik|aim|lanes|trajectory|sweeps|springs|blades|click|strikes|sound|all|off]",
            "Toggle debug drawing over the game (lines drawn on top, no occlusion tests).", ctx =>
            {
                if (ctx.Args.Length == 0) { ctx.Print($"overlay: {Layers}"); return; }
                foreach (var arg in ctx.Args)
                {
                    switch (arg.ToLowerInvariant())
                    {
                        case "off": case "none": Layers = DebugOverlayLayers.None; break;
                        case "all": Layers = DebugOverlayLayers.All; break;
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

    public override void Update(float deltaTime)
    {
        if (Layers == DebugOverlayLayers.None)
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
        DrawClick();

        if ((Layers & DebugOverlayLayers.Lanes) != 0) DrawLanes();
        if ((Layers & (DebugOverlayLayers.Skeleton | DebugOverlayLayers.Ik)) != 0) DrawRigs();
        if ((Layers & DebugOverlayLayers.Aim) != 0) DrawAims();
        if ((Layers & DebugOverlayLayers.Trajectory) != 0) DrawTrajectories();
        if ((Layers & DebugOverlayLayers.Sweeps) != 0) DrawSweeps();
        if ((Layers & DebugOverlayLayers.Springs) != 0) DrawSprings(); else _springTrails.Clear();
        if ((Layers & DebugOverlayLayers.Strikes) != 0) DrawStrikeTargets();
        if ((Layers & DebugOverlayLayers.Blades) != 0) DrawBlades();
        if ((Layers & DebugOverlayLayers.Sound) != 0) _soundOverlay.Draw(Pen);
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
}

