using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Diagnostics;

/// <summary>What the in-game debug overlay draws (console: <c>overlay</c>).</summary>
[Flags]
public enum DebugOverlayLayers
{
    None = 0,
    /// <summary>Bone-to-parent links of every rig.</summary>
    Skeleton = 1 << 0,
    /// <summary>Each IK chain: effector bone to its target, the target marker, and a tick for a target rotation.</summary>
    Ik = 1 << 1,
    /// <summary>Aim: shoulder to what the crosshair is on.</summary>
    Aim = 1 << 2,
    /// <summary>Lane tracks (every lane's centre line and the track ends) and free-roam zones.</summary>
    Lanes = 1 << 3,
    /// <summary>Where airborne characters will land (ballistic path from their velocity).</summary>
    Trajectory = 1 << 4,
    All = Skeleton | Ik | Aim | Lanes | Trajectory,
}

/// <summary>
/// In-game debug drawing on a full-screen canvas over the game view, with the line-first <see cref="OverlayPen"/>:
/// every link, target, aim, lane and trajectory is drawn as a <b>line</b>, and turns into <b>points</b> only where it
/// passes behind a mesh (map geometry and terrain, or a character's body via its bone colliders).
///
/// <para>A rig's own body does not hide its own skeleton and IK lines by default (they live inside it, so it would turn
/// all of them into points); <c>overlay self</c> toggles that.</para>
///
/// Overlay / -10: after the frame's camera and final pose, just before WidgetRenderSystem draws the widgets.
/// </summary>
public sealed class DebugOverlaySystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private CombatMovementSystem _movement = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Overlay;
    public override int Order => -10;

    public const string CanvasWidget = "DebugOverlayCanvas";

    public DebugOverlayLayers Layers;
    /// <summary>A rig's own body hides its own skeleton / IK lines.</summary>
    public bool SelfOcclusion;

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
        _console.Commands.Register("overlay", "overlay [skeleton|ik|aim|lanes|trajectory|all|off|self]",
            "Toggle debug drawing over the game: lines, with points only where a line passes behind a mesh.", ctx =>
            {
                if (ctx.Args.Length == 0) { ctx.Print($"overlay: {Layers}{(SelfOcclusion ? ", self-occluding" : "")}"); return; }
                foreach (var arg in ctx.Args)
                {
                    switch (arg.ToLowerInvariant())
                    {
                        case "off": case "none": Layers = DebugOverlayLayers.None; break;
                        case "all": Layers = DebugOverlayLayers.All; break;
                        case "self": SelfOcclusion = !SelfOcclusion; break;
                        default:
                            if (!Enum.TryParse<DebugOverlayLayers>(arg, true, out var layer)) { ctx.Error($"Unknown overlay layer '{arg}'."); return; }
                            Layers ^= layer;
                            break;
                    }
                }
                ctx.Success($"overlay: {Layers}{(SelfOcclusion ? ", self-occluding" : "")}");
            });
    }

    public override void Update(float deltaTime)
    {
        if (Layers == DebugOverlayLayers.None)
        {
            if (_canvas.IsAlive()) OverlayPen.Clear(_canvas);
            return;
        }
        if (!_canvas.IsAlive())
        {
            _canvas = Proto.SpawnWidget(CanvasWidget, layer: 4);
            if (!_canvas.IsAlive()) return;
        }

        Pen.Begin(this, _canvas, OverlayOcclusion.Scene(Core, _damage));
        var scene = Pen.Occlusion;

        if ((Layers & DebugOverlayLayers.Lanes) != 0) DrawLanes();
        if ((Layers & (DebugOverlayLayers.Skeleton | DebugOverlayLayers.Ik)) != 0) DrawRigs(scene);
        if ((Layers & DebugOverlayLayers.Aim) != 0) DrawAims();
        if ((Layers & DebugOverlayLayers.Trajectory) != 0) DrawTrajectories();
        Pen.Occlusion = scene;
    }

    private void DrawRigs(OverlayOcclusionTest? scene)
    {
        _entities.Clear();
        Core.World.Query(in Rigs, (Entity e) => _entities.Add(e));
        foreach (var rig in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) continue;
            Pen.Occlusion = SelfOcclusion ? scene : OverlayOcclusion.Scene(Core, _damage, ignoreRig: rig);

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
                    Pen.Marker(spec.TargetPosition, IkColor, 7f);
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
            Pen.Occlusion = OverlayOcclusion.Scene(Core, _damage, ignoreRig: e);
            var origin = aim.Origin.ToDouble();
            var end = aim.HasTarget ? aim.Target.ToDouble() : origin + (aim.Direction * MathF.Max(1f, aim.TargetDistance)).ToDouble();
            Pen.Line(origin, end, AimColor, 2f);
            Pen.Marker(end, AimColor, 7f);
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
            Pen.Occlusion = OverlayOcclusion.Scene(Core, _damage, ignoreRig: e);
            var pos = e.Get<TransformComponent>().Position;
            Vector3 up = Vector3.Transform(Vector3.UnitY, e.Get<TransformComponent>().Rotation);
            const float horizon = 1.6f;
            int n = _path.Length - 1;
            for (int i = 0; i <= n; i++)
            {
                float t = horizon * i / n;
                _path[i] = pos + (move.Velocity * t - up * (0.5f * move.Gravity * t * t)).ToDouble();
            }
            Pen.Polyline(_path, TrajectoryColor, 2f);
        }
    }
}
