using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Moves every character with a <see cref="CombatMovementComponent"/> (player and enemies alike) and feeds the result to
/// <see cref="ProceduralLocomotionComponent.MoveSpeed"/>/<see cref="ProceduralLocomotionComponent.MoveDirection"/> so the
/// gait follows the real velocity.
///
/// <list type="bullet">
/// <item><b>Lane mode</b>: on the nearest <see cref="LaneTrackComponent"/>, free movement along the track and hops between
/// its lanes (move up/down at <see cref="CombatMovementComponent.LaneSwitchSpeed"/>, or a sidestep: a fast hop with
/// evasion frames). The character faces along the track.</item>
/// <item><b>Free mode</b> inside a <see cref="FreeRoamZoneComponent"/> (or with no track). Over the shoulder
/// (<see cref="CombatMovementComponent.CameraRelativeMove"/>) the keys move relative to the camera and the body turns to
/// the way it goes, or, locked to the aim, holds the aim and strafes or backpedals (see CameraRelativeFree). Otherwise
/// God Hand-style tank controls: turn left/right, forward/back along the facing. Leaving the zone glides back onto the nearest lane.</item>
/// <item><b>Track ends</b> (<see cref="LaneTrackComponent.EndMin"/>/<see cref="LaneTrackComponent.EndMax"/>): a Block end clamps
/// the character to the track; an Arena end lets it run off into free mode (still running the way it went while that key
/// is held, see <see cref="CombatMovementComponent.ArenaCarry"/>) and hands back to lane mode a little inside the end.</item>
/// <item><b>Speed and air moves</b>: dash, backdash (evasion frames), jumps, side wall runs with low gravity and wall jumps,
/// head-on wall climbs that end in a flip off the wall.</item>
/// </list>
///
/// Ground, steps and walls come from <see cref="Core.WorldQuery"/> (the client's Bepu statics: terrain chunks and map
/// boxes; the server's map boxes), so the dedicated server simulates the same movement. Characters that are ragdolled, knocked down or dead do not move. Runs at Main / -70: after input
/// (-75), before hit reactions and animation evaluation, so the pose is built from this frame's position.
/// </summary>
public sealed class CombatMovementSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -70;

    [Dependency] private LedgeMovementSystem _ledges = default!;
    [Dependency] private ClimbMovementSystem _climbs = default!;
    [Dependency] private WallRunMovementSystem _wallRuns = default!;
    [Dependency] private LaneTrackSystem _lanes = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private FloatMovementSystem _floating = default!;
    [Dependency] private SwimMovementSystem _swimming = default!;
    [Dependency] private WindSystem _wind = default!;
    [Dependency] private AirstreamSystem _stream = default!;
    [Dependency] private SitMovementSystem _sitting = default!;
    [Dependency] private ScrambleMovementSystem _scrambles = default!;
    [Dependency] private TransformRecursionSystem _transforms = default!;

    /// <summary>Marks the character as having left its lane (a jump rides off it) or not.</summary>
    public void SetLeftLane(Entity e, bool left) => _leftLane[e] = left;

    /// <summary>
    /// Transforms climbing/ledge/wall-run normals, velocity, maneuver direction, and yaw into the new origin's frame
    /// whenever a character switches spaces (e.g. climbing or jumping between two ships/stations), preventing sudden
    /// wrong-way pivots on the next movement tick.
    /// </summary>
    [Event]
    public void OnSpaceCrossed(Entity<CombatMovementComponent> ent, ref SpaceCrossedEvent ev)
    {
        ref var move = ref ent.Comp;
        // SpaceSystem.Cross already rotated Velocity (plus Added) and Yaw via SpaceSystem.Turn before raising SpaceCrossedEvent;
        // only transform the extra movement fields (WallNormal, PendingHitVelocity, ManeuverDirection, MoveDirection) here!
        TransformMovementForSpace(ent, ref move, in ev, transformVelocityAndYaw: false);
    }

    /// <summary>Pure helper (also used by unit tests) to transform movement state across a <see cref="SpaceCrossedEvent"/>.</summary>
    public static void TransformMovementForSpace(Entity entity, ref CombatMovementComponent move, in SpaceCrossedEvent ev, bool transformVelocityAndYaw = true)
    {
        Quaternion turn = ev.Turn.LengthSquared() > 1e-8f ? Quaternion.Normalize(ev.Turn) : Quaternion.Identity;
        if (transformVelocityAndYaw)
            move.Velocity = ev.Linear(move.Velocity, Vector3.Zero);
        if (move.PendingHitVelocity.LengthSquared() > 1e-6f)
            move.PendingHitVelocity = Vector3.Transform(move.PendingHitVelocity, turn);
        if (move.WallNormal.LengthSquared() > 1e-6f)
            move.WallNormal = Vector3.Normalize(Vector3.Transform(move.WallNormal, turn));
        if (move.ManeuverDirection.LengthSquared() > 1e-6f)
            move.ManeuverDirection = Vector3.Normalize(Vector3.Transform(move.ManeuverDirection, turn));

        bool alive = SkeletonHierarchy.IsAlive(entity);
        Vector3 up = alive && entity.Has<TransformComponent>()
            ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, entity.Get<TransformComponent>().Rotation))
            : Vector3.UnitY;

        if (move.Mode is MovementMode.Climb or MovementMode.Scramble or MovementMode.LedgeHang or MovementMode.LedgeClimb && move.WallNormal.LengthSquared() > 1e-6f)
        {
            Vector3 flatNormal = move.WallNormal - up * Vector3.Dot(move.WallNormal, up);
            if (flatNormal.LengthSquared() > 1e-6f)
            {
                move.WallNormal = Vector3.Normalize(flatNormal);
                move.Yaw = YawOf(up, -move.WallNormal);
            }
        }
        else if (transformVelocityAndYaw && alive && entity.Has<TransformComponent>())
        {
            Vector3 fwd = Vector3.Transform(Vector3.UnitZ, entity.Get<TransformComponent>().Rotation);
            move.Yaw = YawOf(up, fwd);
        }

        if (alive && entity.Has<ProceduralLocomotionComponent>())
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            if (loco.MoveDirection.LengthSquared() > 1e-6f)
                loco.MoveDirection = Vector3.Normalize(Vector3.Transform(loco.MoveDirection, turn));
        }
    }

    /// <summary>Capsule-ish body radius used for wall collision (m).</summary>
    public float BodyRadius = 0.3f;
    /// <summary>Character height used for wall probes (m above the feet).</summary>
    public float ProbeHeight = 1.0f;
    /// <summary>Longest drop the ground probe looks for (m). No ground within it: the character falls (on planets, whose
    /// terrain colliders stream in, it keeps its height instead).</summary>
    public float GroundSearch = 60f;


    private readonly QueryDescription _movers = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<Entity> _entities = new();
    private readonly Dictionary<Entity, bool> _laneAxisHeld = new();
    private readonly Dictionary<Entity, float> _hopSpeed = new();
    private readonly Dictionary<Entity, bool> _leftLane = new();
    /// <summary>Characters that hopped off the side of a track: free until they are outside its capture zone.</summary>
    private readonly HashSet<Entity> _sideExit = new();
    private readonly Dictionary<Entity, bool> _backpedal = new();
    /// <summary>Last frame's Roll key per character (a roll starts on the press).</summary>
    private readonly Dictionary<Entity, bool> _rollWasHeld = new();
    /// <summary>Last frame's Duck/Crouch key per character (tapping Crouch while crawling flips front/back crawl).</summary>
    private readonly Dictionary<Entity, bool> _duckWasHeld = new();
    /// <summary>Down, the quick get-up waits for a fresh press: keys still held from before the fall must be let go first.</summary>
    private readonly Dictionary<Entity, bool> _getUpArmed = new();

    private int _moveFrame;
    public double ProfStandMs, ProfSwimMs, ProfWallsMs, ProfDepenMs, ProfGroundMs, ProfHeadMs, ProfBumpMs;

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        if (dt <= 0f) return;
        _moveFrame++;
        ProfStandMs = ProfSwimMs = ProfWallsMs = ProfDepenMs = ProfGroundMs = ProfHeadMs = ProfBumpMs = 0;

        _lanes.Refresh();
        _scrambles.RefreshLadders();

        _entities.Clear();
        Core.World.Query(in _movers, (Entity e) => _entities.Add(e));

        bool crowd = _entities.Count > 60;
        foreach (var entity in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(entity)) continue;
            // Dead bodies are posed purely by ragdoll/sleep physics; Procedural Motion Editor previews drive their own stage!
            if (entity.Has<DeadComponent>() || entity.Get<CombatMovementComponent>().EditorPreview) continue;
            // A client only simulates what it owns: replicated characters move by server snapshots, except the one it
            // controls (predicted locally, corrected by ClientPacketConsumerSystem).
            if (!Core.IsServer && entity.Has<NetworkIdComponent>() && !entity.Has<PredictedLocallyComponent>()) continue;
            float stepDt = dt;
            if (crowd && entity.Has<Asswipe.Shared.Components.AI.AiComponent>())
            {
                ref readonly var cm = ref entity.Get<CombatMovementComponent>();
                if (!cm.PlayerControlled && cm.Grounded && cm.Velocity.LengthSquared() < 100f)
                {
                    if (((entity.Id + _moveFrame) & 1) != 0) continue;
                    stepDt = MathF.Min(0.08f, dt * 2f);
                }
            }
            var prevT = entity.Get<TransformComponent>();
            var prevPos = prevT.Position;
            var prevRot = prevT.Rotation;
            Step(entity, stepDt);
            ref var curT = ref entity.Get<TransformComponent>();
            bool moved = Vector3D.DistanceSquared(curT.Position, prevPos) > 1e-8 || MathF.Abs(Quaternion.Dot(curT.Rotation, prevRot)) < 0.9999995f;
            // Use zero-archetype-churn fast dirty queue; for distant unparented AI, update root WorldMatrix immediately and propagate 72-bone children every 2nd frame.
            if (moved)
            {
                bool aiRoot = entity.Has<Asswipe.Shared.Components.AI.AiComponent>() && !entity.Has<ParentComponent>();
                if (aiRoot && ((entity.Id + _moveFrame) & 1) != 0)
                    curT.WorldMatrix = curT.LocalMatrix;
                else
                    _transforms.MarkDirty(entity);
            }
        }
        long tb = System.Diagnostics.Stopwatch.GetTimestamp();
        Bump(dt);
        ProfBumpMs = System.Diagnostics.Stopwatch.GetElapsedTime(tb).TotalMilliseconds;
    }

    // =========================================================================================================
    // Bumpers between characters
    // =========================================================================================================

    /// <summary>Characters closer than twice this (m, across the ground) push apart. Roughly a body's width: fighters may close in tight.</summary>
    public float BumperRadius = 0.4f;
    /// <summary>Share of the overlap resolved per frame (soft: a crowd settles over a few frames instead of popping).</summary>
    public float BumperStiffness = 0.6f;
    /// <summary>Vertical reach (m) of a character's bumper: above it (a jump over someone) the two do not touch.</summary>
    public float BumperHeight = 1.6f;
    /// <summary>Share of the wielded weapon's reach past the hand (m) added to its wielder's bumper radius, so two armed
    /// fighters keep their blades' length between them (0 = weapons do not widen the bumper).</summary>
    public float BumperWeaponShare = 0f;
    /// <summary>Most (m) the weapon can add to one character's bumper radius.</summary>
    public float BumperWeaponMax = 1.2f;

    /// <summary>One character's bumper radius (m): the body's, plus its weapon's reach, both tightened by a clinch.</summary>
    public float BumperRadiusOf(in CombatMovementComponent m)
    {
        float weaponReach = m.WeaponTucked ? 0f : Math.Clamp(m.WeaponBumperReach * BumperWeaponShare, 0f, BumperWeaponMax);
        return (BumperRadius + weaponReach) * Math.Clamp(m.BumperScale, 0.3f, 1f);
    }

    private const double BumperCellSize = 2.5;
    private readonly List<int> _ownedBumpers = new();
    private readonly List<(Entity E, Vector3D<double> Pos, Vector3 Up, float Mass, bool Ours, float Radius)> _bumpers = new();
    private readonly Dictionary<(long, long, long), List<int>> _bumperGrid = new();
    private readonly List<List<int>> _bumperBuckets = new();
    private readonly Stack<List<int>> _bumperPool = new();

    private static (long, long, long) BumperCell(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / BumperCellSize), (long)Math.Floor(p.Y / BumperCellSize), (long)Math.Floor(p.Z / BumperCellSize));

    /// <summary>
    /// Characters moved kinematically and nothing kept them apart, so two could walk into (and through) each other. Each
    /// overlapping pair is pushed apart across the ground, split by mass (all of it onto ours when the other one is a
    /// replicated character this client does not simulate), and the closing part of their velocities is removed.
    /// </summary>
    private void Bump(float dt)
    {
        _ownedBumpers.Clear();
        _bumpers.Clear();
        for (int i = 0; i < _bumperBuckets.Count; i++)
        {
            _bumperBuckets[i].Clear();
            _bumperPool.Push(_bumperBuckets[i]);
        }
        _bumperBuckets.Clear();
        _bumperGrid.Clear();

        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CombatMovementComponent>() || !e.Has<TransformComponent>() || IsDisabled(e)) continue;
            var pos = e.Get<TransformComponent>().Position;
            // Whoever sits stays there: the other one gives way.
            bool ours = (Core.IsServer || !e.Has<NetworkIdComponent>() || e.Has<PredictedLocallyComponent>()) && e.Get<CombatMovementComponent>().Mode != MovementMode.Sit;
            ref readonly var mover = ref e.Get<CombatMovementComponent>();
            int idx = _bumpers.Count;
            _bumpers.Add((e, pos, UpOf(e), MathF.Max(1f, mover.Mass), ours, BumperRadiusOf(mover)));
            if (ours) _ownedBumpers.Add(idx);
            var cell = BumperCell(pos);
            if (!_bumperGrid.TryGetValue(cell, out var bucket))
            {
                bucket = _bumperPool.Count > 0 ? _bumperPool.Pop() : new List<int>(4);
                _bumperGrid[cell] = bucket;
                _bumperBuckets.Add(bucket);
            }
            bucket.Add(idx);
        }

        if (_ownedBumpers.Count == 0 || _bumpers.Count < 2) return;

        for (int oi = 0; oi < _ownedBumpers.Count; oi++)
        {
            int i = _ownedBumpers[oi];
            var a = _bumpers[i];
            var (cx, cy, cz) = BumperCell(a.Pos);
            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            for (long dz = -1; dz <= 1; dz++)
            {
                if (!_bumperGrid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                for (int bi = 0; bi < bucket.Count; bi++)
                {
                    int j = bucket[bi];
                    if (j == i) continue;
                    var b = _bumpers[j];
                    // Owned-owned pairs resolve once (i < j); owned-remote pairs resolve when a is owned and b is remote.
                    if (b.Ours && j < i) continue;
                    float reach = a.Radius + b.Radius;
                    Vector3 d = (b.Pos - a.Pos).ToFloat();
                    Vector3 up = a.Up;
                    float vertical = Vector3.Dot(d, up);
                    if (MathF.Abs(vertical) > BumperHeight) continue;
                    Vector3 across = d - up * vertical;
                    float dist2 = across.LengthSquared();
                    if (dist2 >= reach * reach) continue;
                    float dist = MathF.Sqrt(dist2);
                    Vector3 n;
                    if (dist > 1e-4f) n = across / dist;
                    else n = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ));
                    float push = (reach - dist) * Math.Clamp(BumperStiffness, 0f, 1f);
                    float shareA = b.Ours ? b.Mass / (a.Mass + b.Mass) : 1f;
                    float shareB = 1f - shareA;
                    if (shareA > 0f) Shove(a.E, -n * push * shareA, -n);
                    if (shareB > 0f) Shove(b.E, n * push * shareB, n);
                    a = _bumpers[i] = (a.E, a.E.Get<TransformComponent>().Position, a.Up, a.Mass, a.Ours, a.Radius);
                    _bumpers[j] = (b.E, b.E.Get<TransformComponent>().Position, b.Up, b.Mass, b.Ours, b.Radius);
                }
            }
        }
    }

    /// <summary>Moves a character by <paramref name="offset"/> and drops the part of its velocity heading against <paramref name="away"/>.</summary>
    private static void Shove(Entity e, Vector3 offset, Vector3 away)
    {
        ref var t = ref e.Get<TransformComponent>();
        t.Position += offset.ToDouble();
        ref var move = ref e.Get<CombatMovementComponent>();
        float closing = Vector3.Dot(move.Velocity, away);
        if (closing < 0f) move.Velocity -= away * closing;
    }

    // =========================================================================================================
    // Per character
    // =========================================================================================================

    private void Step(Entity entity, float dt)
    {
        if (!entity.Has<BodyUpComponent>()) AddComponent(entity, new BodyUpComponent());
        ref var move = ref entity.Get<CombatMovementComponent>();
        ref var transform = ref entity.Get<TransformComponent>();
        if (_sitting.Sit(entity, ref move, ref transform, dt))
        {
            if (entity.Has<ProceduralLocomotionComponent>()) entity.Get<ProceduralLocomotionComponent>().MoveSpeed = 0f;
            _rollWasHeld[entity] = move.Intent.Roll;
            return;
        }
        long tStand = System.Diagnostics.Stopwatch.GetTimestamp();
        Vector3 drifted = entity.Get<BodyUpComponent>().Drift;
        Vector3 up = _gravity.Stand(entity, ref move, ref transform, dt);
        ProfStandMs += System.Diagnostics.Stopwatch.GetElapsedTime(tStand).TotalMilliseconds;
        Vector3D<double> pos = transform.Position;

        if (!move.Initialized) Initialize(entity, ref move, transform, up);

        move.HasGroundPush = false;
        move.GroundPush = Vector3.Zero;
        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();
        if (IsDisabled(entity))
        {
            // Knocked down: a fresh Jump or Roll (Ctrl) press ALWAYS triggers quick get-up immediately (even if WASD
            // was already held when knocked down!). Plain movement keys still require letting go once after falling.
            bool freshAction = move.Intent.Jump || (move.Intent.Roll && !_rollWasHeld.GetValueOrDefault(entity));
            bool moveAsking = move.Intent.Move.LengthSquared() > 0.25f;
            bool wasDown = move.Mode == MovementMode.Disabled;
            bool armed = wasDown && _getUpArmed.GetValueOrDefault(entity);
            if (!moveAsking && !move.Intent.Roll) armed = true;
            _getUpArmed[entity] = armed;
            move.GetUpRequested = (wasDown && freshAction) || (armed && (moveAsking || move.Intent.Roll));
            move.GetUpMove = move.Intent.Move;
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Mode = MovementMode.Disabled;
            move.SquaredUp = false; // no combat stance on a body that is down, staggered or dying
            move.Velocity = Vector3.Zero;
            move.Intent = default;
            move.Maneuver = Maneuver.None;
            if (hasLoco) entity.Get<ProceduralLocomotionComponent>().MoveSpeed = 0f;
            return;
        }
        if (move.Mode == MovementMode.Disabled)
        {
            // Back on its feet (get-up moved the root): re-acquire the lane and heading.
            move.Mode = MovementMode.Lane;
            move.Initialized = false;
            Initialize(entity, ref move, transform, up);
            if (move.CarryVelocity != Vector3.Zero) move.Velocity = move.CarryVelocity;
            move.CarryVelocity = Vector3.Zero;
        }
        if (move.CarryFlight)
        {
            move.CarryFlight = false;
            move.Grounded = false;
            move.Mode = MovementMode.Airborne;
            _leftLane[entity] = !move.InFreeZone; // like a wall jump: fly on, land back on the nearest lane
        }

        // Whoever is in water swims, even where nothing pulls because the car around them sinks.
        long tSwim = System.Diagnostics.Stopwatch.GetTimestamp();
        bool inWaterOrFloat = _swimming.Step(entity, ref move, ref transform, up, dt) || _floating.Step(entity, ref move, ref transform, dt);
        ProfSwimMs += System.Diagnostics.Stopwatch.GetElapsedTime(tSwim).TotalMilliseconds;
        if (inWaterOrFloat)
        {
            if (hasLoco) entity.Get<ProceduralLocomotionComponent>().MoveSpeed = 0f;
            _rollWasHeld[entity] = move.Intent.Roll;
            return;
        }

        move.EvadeTime = MathF.Max(0f, move.EvadeTime - dt);
        move.DashCooldownLeft = MathF.Max(0f, move.DashCooldownLeft - dt);
        _wallRuns.TickTimers(entity, dt);

        // Where are we: track + zone.
        int trackIndex = move.VelocityFacing ? -1 : _lanes.NearestTrack(pos); // Overgrowth movement: free everywhere
        if (_sideExit.Contains(entity))
        {
            if (trackIndex < 0) _sideExit.Remove(entity);
            else trackIndex = -1; // still leaving the track sideways
        }
        bool inZone = _lanes.InZone(pos);
        bool wasReleased = _lanes.IsReleasedToArena(entity);
        bool released = _lanes.UpdateArenaRelease(entity, pos, trackIndex);
        bool free = trackIndex < 0 || inZone || released;
        // Ran off an Arena end: keep going the same way while the key that took us there stays held.
        if (released && !wasReleased && trackIndex >= 0 && !move.InFreeZone && MathF.Abs(move.Intent.Move.X) > 0.1f)
        {
            move.ArenaCarry = MathF.Sign(move.Intent.Move.X);
            var along = Vector3.Transform(Vector3.UnitX, _lanes.TrackAt(trackIndex).Rotation);
            move.ArenaCarryYaw = YawOf(up, along * move.ArenaCarry);
        }
        if (!free) move.ArenaCarry = 0;
        bool enteredLane = move.InFreeZone && !free;
        move.InFreeZone = free;
        TrackFrame frame = trackIndex >= 0 ? TrackFrame.From(_lanes.TrackAt(trackIndex).Rotation, _lanes.TrackAt(trackIndex).Track) : default;
        Vector3 trackRel = trackIndex >= 0 ? (pos - _lanes.TrackAt(trackIndex).Origin).ToFloat() : Vector3.Zero;
        if (enteredLane)
        {
            move.TargetLane = move.Lane = frame.NearestLane(frame.Project(trackRel).Across);
            _hopSpeed[entity] = move.LaneSwitchSpeed;
        }

        Vector3 forward = Forward(up, move.Yaw);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, up));
        Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent? postureCfg =
            entity.Has<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>()
                ? entity.Get<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>()
                : null;

        // Unified whole-body posture transitions (Stand/Crouch <-> Prone/Supine crawl, ground roll-over, and ragdoll get-up):
        // No dead input lock! Early phase braces on hands/elbows/knees; once lead foot locks in half-kneeling (>= RightingSteerPhase),
        // the player can steer & step out smoothly, hold Crouch to finish crouched, or tap Crawl to drop back down.
        // SlowWalk slows transitions smoothly for quiet stealth!
        move.SlowWalkActive = move.Intent.SlowWalk;
        float transitionSpeedScale = 1f;
        if (move.PostureTransition != PostureTransition.None)
        {
            if (!move.Grounded)
            {
                move.PostureTransition = PostureTransition.None;
                move.PosturePhase = 0f;
                move.PostureBackGetUp = false;
                move.GetUpKind = GetUpKind.None;
            }
            else
            {
                float dur = MovementManeuvers.PostureTransitionDuration(move.PostureTransition, postureCfg);
                // Backward prone get-up SAVES TIME (~0.65x duration): pushes CoM straight backward ABOVE the already-planted legs
                // instead of spending time dragging the legs forward underneath the CoM!
                if (move.PostureTransition == PostureTransition.ProneToStand && move.PostureBackGetUp)
                    dur *= 0.65f;
                if (move.SlowWalkActive) dur /= 0.62f; // Slow, quiet stealth transition cadence!
                float prevPhase = move.PosturePhase;
                move.PosturePhase = MathF.Min(1f, move.PosturePhase + dt / dur);
                if (move.GetUpKind != GetUpKind.None) move.GetUpTime += dt;

                // Backward prone get-up: push CoM rearward over the planted feet (0..0.38) and pivot 180° on both feet (0.34..0.84)!
                if (move.PostureTransition == PostureTransition.ProneToStand && move.PostureBackGetUp)
                {
                    if (move.PosturePhase <= 0.38f)
                    {
                        // Physically shove CoM backward over the already-planted legs (~0.42 m total over phase 0..0.38)
                        float pushSpd = 0.42f / MathF.Max(0.08f, dur * 0.38f);
                        move.Velocity = -forward * pushSpd;
                    }
                    float a = Math.Clamp((prevPhase - 0.34f) / 0.50f, 0f, 1f);
                    float b = Math.Clamp((move.PosturePhase - 0.34f) / 0.50f, 0f, 1f);
                    float sa = a * a * (3f - 2f * a);
                    float sb = b * b * (3f - 2f * b);
                    float dTurn = (sb - sa) * MathF.PI * (move.PostureBackTurnSign < 0f ? -1f : 1f);
                    if (MathF.Abs(dTurn) > 1e-6f)
                    {
                        move.Yaw = LaneMath.WrapAngle(move.Yaw + dTurn);
                        forward = Forward(up, move.Yaw);
                        right = Vector3.Normalize(Vector3.Cross(forward, up));
                    }
                }

                bool rising = move.PostureTransition is PostureTransition.ProneToStand or PostureTransition.SupineToStand;
                bool dropping = move.PostureTransition is PostureTransition.StandToProne or PostureTransition.StandToSupine;
                if (rising) move.PostureEndInCrouch = move.Intent.Duck;

                float steerAt = (move.PostureTransition == PostureTransition.ProneToStand && move.PostureBackGetUp)
                    ? 0.50f
                    : (postureCfg is { RightingSteerPhase: > 0.2f } pcfg ? pcfg.RightingSteerPhase : 0.66f);
                if (rising)
                {
                    if (move.PosturePhase < steerAt)
                    {
                        transitionSpeedScale = 0f;
                        move.Intent.Jump = false;
                        move.Intent.Roll = false;
                    }
                    else
                    {
                        // Smoothly ramp walking step-out speed as legs drive up from half-kneeling!
                        transitionSpeedScale = 0.65f * Math.Clamp((move.PosturePhase - steerAt) / MathF.Max(0.05f, 1f - steerAt), 0f, 1f);
                        move.Intent.Jump = false;
                    }
                }
                else if (dropping)
                {
                    // Allow slight decelerating momentum into the drop rather than sliding at full walk speed
                    transitionSpeedScale = 0.35f * (1f - move.PosturePhase);
                    move.Intent.Jump = false;
                    move.Intent.Roll = false;
                }
                else // ProneToSupine / SupineToProne roll-over
                {
                    transitionSpeedScale = 0.10f;
                    move.Intent.Jump = false;
                    move.Intent.Roll = false;
                }

                if (move.PosturePhase >= 1f)
                {
                    var finished = move.PostureTransition;
                    move.PostureTransition = PostureTransition.None;
                    move.PosturePhase = 0f;
                    move.PostureBackGetUp = false;
                    move.GetUpKind = GetUpKind.None;
                    if (finished is PostureTransition.ProneToStand or PostureTransition.SupineToStand)
                    {
                        move.CrawlHeld = false;
                        move.CrawlManual = false;
                        move.CrawlSupine = false;
                        move.CrawlWeight = 0f;
                        move.CrawlSupineBlend = 0f;
                        move.Mode = free ? MovementMode.Free : MovementMode.Lane;
                        move.Crouch = move.PostureEndInCrouch ? 1f : 0f;
                        move.CrouchVelocity = 0f;
                    }
                    else if (finished is PostureTransition.StandToProne or PostureTransition.StandToSupine)
                    {
                        move.CrawlHeld = true;
                        move.CrawlWeight = 1f;
                        move.CrawlSupine = finished == PostureTransition.StandToSupine;
                        move.CrawlSupineBlend = move.CrawlSupine ? 1f : 0f;
                        move.Mode = MovementMode.Crawl;
                    }
                    else if (finished is PostureTransition.ProneToSupine or PostureTransition.SupineToProne)
                    {
                        move.CrawlHeld = true;
                        move.CrawlWeight = 1f;
                        move.CrawlSupine = finished == PostureTransition.ProneToSupine;
                        move.CrawlSupineBlend = move.CrawlSupine ? 1f : 0f;
                        move.Mode = MovementMode.Crawl;
                    }
                }
            }
        }
        else if (move.GetUpKind != GetUpKind.None)
        {
            move.GetUpTime += dt;
            if (move.GetUpTime >= move.GetUpHold + move.GetUpRise) move.GetUpKind = GetUpKind.None;
            else { move.Intent.Move = Vector2.Zero; move.Intent.Jump = false; move.Intent.Roll = false; move.Velocity = Vector3.Zero; }
        }

        float vUp = Vector3.Dot(move.Velocity, up);
        Vector3 hVel = Upright.Level(move.Velocity - drifted, up);
        // On a curved planet "up" turns a little as the character moves; don't let that leak into a vertical speed.
        if (move.Grounded && move.Mode != MovementMode.WallRun && MathF.Abs(vUp) < 0.5f) vUp = 0f;
        if (entity.Has<LostLegsComponent>()) MovementManeuvers.WithLostLegs(ref move.Intent, entity.Get<LostLegsComponent>());
        var intent = move.Intent;
        move.GetUpRequested = false;

        // Dedicated MGSV controls:
        // - Ctrl (Crouch / Duck): Toggle (default) or Hold Crouch, +Shift = Crouch-Run, Sprint+Ctrl = CrouchSlide, Crawling+Ctrl = Front/Back Flip!
        // - C (Roll / DiveTap): Tap = MGSV Dolphin Dive -> Prone Slide -> Prone; Hold (> 0.14s) = Parkour Dive-Leap -> Shoulder Roll!
        // - Z / Tab (Crawl): Toggle Prone / Crawl with whole-body VanSant transitions!
        bool rollPressed = intent.Roll && !_rollWasHeld.GetValueOrDefault(entity);
        bool duckPressed = intent.DuckPressed || (intent.Duck && !_duckWasHeld.GetValueOrDefault(entity));
        if (move.BufferedJumpTime > 0f) move.BufferedJumpTime = MathF.Max(0f, move.BufferedJumpTime - dt);
        if (move.BufferedDiveTime > 0f) move.BufferedDiveTime = MathF.Max(0f, move.BufferedDiveTime - dt);
        if (intent.Jump) move.BufferedJumpTime = 0.13f;
        if (intent.DiveTap || rollPressed) move.BufferedDiveTime = 0.13f;

        // Voluntary Handstand / Somersault-to-Hands test toggle (H key or `handstand` console command).
        if (move.Grounded && move.Maneuver == Maneuver.None)
        {
            if (intent.HandstandToggle)
            {
                if (move.Handstand == HandstandPhase.None)
                {
                    move.CrawlHeld = false;
                    move.CrawlManual = false;
                    move.Handstand = HandstandPhase.ArchPlant;
                    move.HandstandTime = 0f;
                    move.HandstandTilt = Vector2.Zero;
                    move.HandstandTiltVel = Vector2.Zero;
                }
                else if (move.Handstand != HandstandPhase.Exit)
                {
                    move.Handstand = HandstandPhase.Exit;
                    move.HandstandTime = 0f;
                }
            }
            else if (move.Handstand != HandstandPhase.None && move.Handstand != HandstandPhase.Exit && intent.Jump)
            {
                move.Handstand = HandstandPhase.Exit;
                move.HandstandTime = 0f;
                intent.Jump = false;
                move.Intent.Jump = false;
            }
        }
        else if (!move.Grounded && move.Handstand != HandstandPhase.None)
        {
            move.Handstand = HandstandPhase.None;
            move.HandstandTime = 0f;
        }

        if (move.Handstand != HandstandPhase.None)
        {
            StepHandstandPhysics(ref move, intent, dt, ref hVel);
            intent.Move = Vector2.Zero;
            intent.Run = false;
            intent.Duck = false;
            intent.Roll = false;
            intent.FaceLook = false;
        }

        // Voluntary Crawl toggle (Tab / Z) and Jump stand-up from prone:
        // Uses the unified whole-body PostureTransition state machine; holding BACKWARD triggers the push-back + two-foot 180° pivot get-up!
        Vector3 preWish = WishDirection(entity, in move, intent, up, forward, right, free, frame);
        if (move.Grounded && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Crawl)
        {
            float leadMirror = entity.Has<ProceduralLocomotionComponent>() && entity.Get<ProceduralLocomotionComponent>().IdleLeadSign < 0f ? -1f : 1f;
            if (intent.CrawlToggle)
            {
                if (!move.CrawlHeld && move.PostureTransition is PostureTransition.None or PostureTransition.ProneToStand or PostureTransition.SupineToStand)
                {
                    move.CrawlManual = true;
                    move.PostureBackGetUp = false;
                    MovementManeuvers.StartPostureTransition(ref move, PostureTransition.StandToProne, mirror: leadMirror, endInCrouch: move.Crouch > 0.45f);
                }
                else if (move.CrawlHeld && HasHeadroom(pos, up, 1.05f) && move.PostureTransition is PostureTransition.None or PostureTransition.StandToProne or PostureTransition.StandToSupine)
                {
                    move.CrawlManual = false;
                    move.ProneHeadDown = false;
                    var rise = move.CrawlSupine ? PostureTransition.SupineToStand : PostureTransition.ProneToStand;
                    bool wantBack = rise == PostureTransition.ProneToStand && preWish.LengthSquared() > 0.04f && Vector3.Dot(preWish, forward) < -0.35f;
                    move.PostureBackGetUp = wantBack;
                    move.PostureBackTurnSign = wantBack && Vector3.Dot(preWish, -right) < 0f ? -1f : 1f;
                    MovementManeuvers.StartPostureTransition(ref move, rise, mirror: leadMirror, endInCrouch: intent.Duck);
                }
            }
            else if (move.CrawlHeld && move.PostureTransition == PostureTransition.None && duckPressed && HasHeadroom(pos, up, 1.05f))
            {
                // Pressing Ctrl while prone/crawling rises smoothly straight into Crouch (uses fast backward CoM-over-legs get-up if holding back!)
                move.CrawlManual = false;
                move.CrawlAiming = false;
                move.CrawlBarrelRolling = false;
                move.ProneHeadDown = false;
                var rise = move.CrawlSupine ? PostureTransition.SupineToStand : PostureTransition.ProneToStand;
                bool wantBack = rise == PostureTransition.ProneToStand && preWish.LengthSquared() > 0.04f && Vector3.Dot(preWish, forward) < -0.35f;
                move.PostureBackGetUp = wantBack;
                move.PostureBackTurnSign = wantBack && Vector3.Dot(preWish, -right) < 0f ? -1f : 1f;
                MovementManeuvers.StartPostureTransition(ref move, rise, mirror: leadMirror, endInCrouch: true);
            }
            else if (move.CrawlHeld && move.PostureTransition == PostureTransition.None && intent.Jump && HasHeadroom(pos, up, 1.05f))
            {
                move.CrawlManual = false;
                move.CrawlAiming = false;
                move.CrawlBarrelRolling = false;
                move.ProneHeadDown = false;
                var rise = move.CrawlSupine ? PostureTransition.SupineToStand : PostureTransition.ProneToStand;
                bool wantBack = rise == PostureTransition.ProneToStand && preWish.LengthSquared() > 0.04f && Vector3.Dot(preWish, forward) < -0.35f;
                move.PostureBackGetUp = wantBack;
                move.PostureBackTurnSign = wantBack && Vector3.Dot(preWish, -right) < 0f ? -1f : 1f;
                MovementManeuvers.StartPostureTransition(ref move, rise, mirror: leadMirror, endInCrouch: false);
                intent.Jump = false;
                move.Intent.Jump = false;
            }
        }

        // Two-Stage Prone Drop (when stopped: hips drop flat first, then chest) & Context Hide Head-Down button (N)!
        if (move.CrawlHeld && !move.CrawlSupine && !move.CrawlAiming && !move.CrawlBarrelRolling && move.PostureTransition == PostureTransition.None)
        {
            bool proneMoving = hVel.LengthSquared() > 0.015f || intent.Move.LengthSquared() > 0.04f;
            if (intent.ProneHideToggle)
                move.ProneHeadDown = !move.ProneHeadDown;
            if (proneMoving)
            {
                move.ProneHeadDown = false;
                move.ProneSettleBlend = MathF.Max(0f, move.ProneSettleBlend - 6.5f * dt);
            }
            else
            {
                move.ProneSettleBlend = MathF.Min(1f, move.ProneSettleBlend + 2.2f * dt);
            }
            float targetHd = move.ProneHeadDown ? 1f : 0f;
            move.ProneHeadDownBlend += (targetHd - move.ProneHeadDownBlend) * (1f - MathF.Exp(-5.5f * dt));
        }
        else
        {
            move.ProneHeadDown = false;
            move.ProneSettleBlend = MathF.Max(0f, move.ProneSettleBlend - 8f * dt);
            move.ProneHeadDownBlend = MathF.Max(0f, move.ProneHeadDownBlend - 8f * dt);
        }

        float groundSpeed0 = hVel.Length();
        bool crawlShiftHeld = intent.Run;
        if (move.CrawlHeld || move.PostureTransition != PostureTransition.None) intent.Run = false;
        float speed = RampedSpeed(ref move, intent, dt) * Math.Clamp(move.SpeedFactor, 0.05f, 1f);
        bool crouchRun = !move.CrawlHeld && move.PostureTransition == PostureTransition.None && (intent.Duck || move.Crouch > 0.45f) && intent.Run;
        if (crouchRun)
        {
            float cfgCrouchRun = postureCfg is { CrouchRunSpeed: > 1f } pcfg ? pcfg.CrouchRunSpeed : 3.85f;
            speed = MathF.Max(speed * ActionSpeedScale(entity, ref intent, move.Crouch), cfgCrouchRun * Math.Clamp(move.SpeedFactor, 0.05f, 1f));
        }
        else
        {
            speed *= move.CrawlHeld ? (move.CrawlSupine ? 0.38f : 0.48f) : ActionSpeedScale(entity, ref intent, move.Crouch);
        }
        speed *= transitionSpeedScale;
        if (move.SlowWalkActive && !crouchRun)
            speed *= move.CrawlHeld ? 0.65f : (move.Crouch > 0.45f ? 0.62f : 0.52f);
        // Agility: footwork speed (the square root, so a fast fighter is quicker on its feet without sprinting like a car).
        speed *= MathF.Sqrt(Asswipe.Shared.Components.Body.AttributesComponent.AgilityOf(entity));
        // Pain and brain damage slow the feet (NerveSystem; multiplies with the rest).
        speed *= Asswipe.Shared.Components.Body.NerveComponent.MoveScaleOf(entity);

        // The direction the keys push this frame (unit, ground plane; zero with nothing held). Overgrowth movement reads them
        // relative to the camera; everything else relative to the body (tank) or the track.
        Vector3 wish = WishDirection(entity, in move, intent, up, forward, right, free, frame);
        move.WishDirection = wish;

        if (move.TicTacTimer > 0f) move.TicTacTimer = MathF.Max(0f, move.TicTacTimer - dt);
        if (move.HailMaryTimer > 0f) move.HailMaryTimer = MathF.Max(0f, move.HailMaryTimer - dt);
        if (move.PoleCooldown > 0f) move.PoleCooldown = MathF.Max(0f, move.PoleCooldown - dt);

        // ------------------------------------------------------------------ Stage 5B pole swing / laché / vertical pole
        if (move.Mode == MovementMode.PoleSwing)
        {
            move.SquaredUp = false;
            StepPoleSwing(entity, ref move, ref transform, pos, up, wish, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            _duckWasHeld[entity] = move.Intent.Duck;
            move.Intent.Jump = false;
            return;
        }
        // ------------------------------------------------------------------ contextual parkour vault (Stage 5A)
        if (move.Mode == MovementMode.Vault)
        {
            move.SquaredUp = false;
            StepVault(entity, ref move, ref transform, pos, up, postureCfg ?? ProceduralMotionConfigComponent.Default, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            _duckWasHeld[entity] = move.Intent.Duck;
            move.Intent.Jump = false;
            return;
        }
        // ------------------------------------------------------------------ ledge hang / climb
        if (move.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb)
        {
            move.SquaredUp = false;
            _ledges.StepLedge(entity, ref move, ref transform, pos, up, wish, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        // ------------------------------------------------------------------ 4-point scramble / trusses / chimney / ladders
        _scrambles.TickCooldown(entity, ref move, dt);
        if (move.Mode == MovementMode.Scramble)
        {
            move.SquaredUp = false;
            _scrambles.StepScramble(entity, ref move, ref transform, pos, up, wish, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        // ------------------------------------------------------------------ climbing
        if (move.Mode == MovementMode.Climb)
        {
            move.SquaredUp = false;
            _climbs.StepClimb(entity, ref move, ref transform, pos, up, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        // Grip (grab on held) only catches edges: a ledge whose top the hands reach, from the ground (pushing into
        // the wall), in the air or off a wall run. It hangs there (shimmy, pull up, drop). Flat walls are not climbed: the
        // free climb below is switched off (StartClimb and StepClimb are kept for later).
        if (intent.Grip && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Airborne or MovementMode.WallRun
            && !_ledges.OnCooldown(entity) && _ledges.TryGripEdge(entity, pos, up, forward, wish, in move, out float gripTop, out Vector3 gripNormal, out float gripDist)
            && (gripTop >= move.HangHeight - 0.35f || LedgeMovementSystem.PushesUp(intent, wish, -gripNormal))) // a low edge (a mantle) only when going up
        {
            move.SquaredUp = false;
            _ledges.GrabLedge(entity, ref move, ref pos, up, gripTop, gripNormal, gripDist, LedgeMovementSystem.PushesUp(intent, wish, -gripNormal));
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);
            if (hasLoco) { ref var l = ref entity.Get<ProceduralLocomotionComponent>(); l.MoveSpeed = 0f; l.PendingTravel = 0f; l.CycleLengthOverride = 0f; }
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        /* Free climbing on any wall (switched off: grip catches edges only).
        if (intent.Grip && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Airborne or MovementMode.WallRun
            && !_climbs.OnCooldown(entity) && _climbs.TryStartClimb(entity, pos, up, forward, wish, in move, out var climbWall))
        {
            _climbs.StartClimb(entity, ref move, ref pos, up, climbWall);
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        */
        _climbs.TickCooldown(entity, dt);
        _ledges.TickCooldown(entity, dt);

        // ------------------------------------------------------------------ MGSV Dolphin Dive (C tap) / Parkour Roll (C hold) / Sprint Crouch-Slide
        bool canAct = move.Mode != MovementMode.WallRun && move.Maneuver == Maneuver.None && move.DashCooldownLeft <= 0f;
        bool aimingNow = entity.Has<AimComponent>() && entity.Get<AimComponent>().Aiming && entity.Has<HeldFirearmComponent>();
        if (canAct && move.Grounded)
        {
            Vector3 facingDir = free ? forward : frame.Along * move.Facing;
            if (move.PendingRoll)
            {
                Vector2 m = move.GetUpMove;
                Vector3 dir = free ? forward * m.Y + right * m.X : frame.Along * m.X;
                if (dir.LengthSquared() < 0.01f) dir = -facingDir;
                move.LocoAction = LocomotionAction.None;
                MovementManeuvers.StartRoll(ref move, Vector3.Normalize(dir), MathF.Max(hVel.Length(), move.RollMinSpeed + 1f), forward, right, fromCrouch: false);
                hVel = move.ManeuverDirection * move.RollSpeed + (free ? Vector3.Zero : frame.Across * Vector3.Dot(hVel, frame.Across));
                move.PendingRoll = false;
                move.GetUpMove = Vector2.Zero;
            }
            else if (move.BufferedDiveTime > 0f && !move.CrawlHeld && move.PostureTransition == PostureTransition.None && move.LocoAction != LocomotionAction.DolphinDive)
            {
                // Frame-1 MGSV Dolphin Dive launch (zero hold-threshold latency!); keeping C held > 0.14s upgrades cleanly into Parkour Roll!
                var cfg = postureCfg ?? Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent.Default;
                Vector3 dir = wish.LengthSquared() > 0.04f ? wish : (hVel.LengthSquared() > 0.25f ? Vector3.Normalize(hVel) : facingDir);
                float diveSpd = MathF.Max(groundSpeed0 * 1.12f, MathF.Max(3.5f, cfg.DolphinDiveSpeed));
                move.LocoAction = LocomotionAction.DolphinDive;
                move.LocoActionTime = 0f;
                move.LocoActionDuration = MathF.Max(0.32f, cfg.DolphinDiveDuration);
                move.LocoActionSpeed = diveSpd;
                move.LocoActionDir = dir;
                move.LocoActionMirror = 1f;
                move.DiveHoldTime = 0f;
                move.BufferedDiveTime = 0f;
                move.Yaw = YawOf(up, dir);
                move.EvadeTime = MathF.Max(move.EvadeTime, 0.30f);
                hVel = dir * diveSpd + (free ? Vector3.Zero : frame.Across * Vector3.Dot(hVel, frame.Across));
            }
            else if (duckPressed && intent.Duck && !move.CrawlHeld && move.PostureTransition == PostureTransition.None
                && move.LocoAction == LocomotionAction.None && groundSpeed0 >= 4.1f && free)
            {
                // MGSV Sprint-to-Crouch low boot/knee slide
                move.LocoAction = LocomotionAction.CrouchSlide;
                move.LocoActionTime = 0f;
                move.LocoActionDuration = 0.38f;
                move.LocoActionSpeed = groundSpeed0;
                move.LocoActionDir = hVel / groundSpeed0;
                move.LocoActionMirror = (hasLoco && entity.Get<ProceduralLocomotionComponent>().CurrentPhase < 0.5f) ? 1f : -1f;
            }
        }
        else if (!move.Grounded && move.LocoAction != LocomotionAction.None)
        {
            move.LocoAction = LocomotionAction.None;
            move.LocoActionTime = 0f;
        }

        // Space with a side or back key while in combat / squared up: directional dodge leap (normal free-roam Space always jumps!).
        if (canAct && move.Grounded && intent.Jump && (move.InCombat || move.SquaredUp) && (MathF.Abs(intent.Move.X) > 0.5f || intent.Move.Y < -0.5f))
        {
            Vector3 leapDir = free
                ? right * intent.Move.X + forward * MathF.Min(0f, intent.Move.Y)
                : frame.Across * intent.Move.X + frame.Along * MathF.Min(0f, intent.Move.Y);
            if (leapDir.LengthSquared() < 1e-4f) leapDir = free ? right * MathF.Sign(intent.Move.X) : frame.Across * MathF.Sign(intent.Move.X);
            leapDir = Vector3.Normalize(leapDir);
            MovementManeuvers.StartManeuver(ref move, Maneuver.Leap, leapDir, move.LeapDistance, move.LeapTime);
            move.EvadeTime = MathF.Max(move.EvadeTime, 0.18f);
            float hop = MathF.Sqrt(2f * MathF.Max(0f, move.Gravity * move.Weight) * move.LeapHeight);
            MovementManeuvers.AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * hop));
            move.Grounded = false;
            move.Mode = MovementMode.Airborne;
            intent.Jump = false;
            move.Intent.Jump = false;
        }

        // Ctrl/Roll in the air: directional aerial flip (Front Flip, Back Flip, Left/Right Side Flip) from WASD wish,
        // falling back to travel velocity (or facing when moving straight up/down)!
        if (rollPressed && !move.Grounded && move.Mode == MovementMode.Airborne && move.Maneuver == Maneuver.None)
        {
            Vector3 dir = wish.LengthSquared() > 0.04f ? Vector3.Normalize(wish)
                : (hVel.LengthSquared() > 0.25f ? Vector3.Normalize(hVel) : (free ? forward : frame.Along * move.Facing));
            MovementManeuvers.StartRoll(ref move, dir, hVel.Length(), forward, right, fromCrouch: false);
            move.Maneuver = Maneuver.AirFlip;
            move.FlipFromRoll = false;
            move.EvadeTime = MathF.Max(move.EvadeTime, move.FlipTime * 0.5f);
        }

        // ------------------------------------------------------------------ horizontal intent
        float acrossVel = 0f;
        Vector3 rollSlopeAccel = Vector3.Zero;
        if (move.Maneuver == Maneuver.AirFlip)
        {
            // Air flip angular rate scales with entry speed when rolling off a ledge, else FlipTime.
            float flipLen = move.FlipFromRoll && move.RollDuration > 0.1f ? Math.Clamp(move.RollDuration, 0.25f, move.FlipTime) : MathF.Max(0.15f, move.FlipTime);
            move.RollPhase = MathF.Min(1f, move.RollPhase + dt / flipLen);
            move.RollAngle = 360f * MovementManeuvers.FlipCurve(move.RollPhase, move.FlipAnticipation);
            if (move.RollPhase >= 1f) { move.RollAngle = 360f; MovementManeuvers.EndManeuver(ref move); move.DashCooldownLeft = 0f; }
        }
        else if (move.Maneuver == Maneuver.Roll)
        {
            // Force-driven ground roll: integrate terrain slope gravity, wind/slipstream, rolling friction, and
            // subtle player push directly onto hVel (hits & wall collisions below also modify hVel before spin advances!).
            Vector3 extAccel = Vector3.Zero;
            if (!entity.Get<BodyUpComponent>().Held)
            {
                var center = pos + (up * _gravity.Rules.CenterHeight).ToDouble();
                if (_wind.Field.Any) extAccel += Upright.Level(_wind.Field.PushAt(center, hVel), up);
                extAccel += Upright.Level(_stream.PushAt(center, hVel), up);
            }
            Vector3 gNorm = move.GroundNormal.LengthSquared() > 0.25f ? move.GroundNormal : up;
            Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent? motionCfg = entity.Has<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>()
                ? entity.Get<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>() : null;
            rollSlopeAccel = MovementManeuvers.ApplyRollForces(ref move, intent, up, gNorm, wish, extAccel, dt, ref hVel, motionCfg);
            if (!free)
            {
                // On a lane: keep rolling velocity along the track while preserving across hop.
                float a = Vector3.Dot(hVel, frame.Along);
                hVel = frame.Along * a + frame.Across * Vector3.Dot(hVel, frame.Across);
            }
        }
        else if (move.Maneuver == Maneuver.Leap)
        {
            hVel = move.ManeuverDirection * MovementManeuvers.LeapSpeed(move.LeapDistance, move.LeapTime, move.ManeuverTime);
        }
        else if (move.Mode == MovementMode.WallRun)
        {
            // keep the wall-run velocity
        }
        else if (move.VelocityFacing)
        {
            float gaitPhase = hasLoco ? entity.Get<ProceduralLocomotionComponent>().CurrentPhase : 0f;
            StepMgsvGroundMove(ref move, intent, wish, up, forward, right, speed, dt, aimingNow, gaitPhase, ref hVel, postureCfg);
            forward = Forward(up, move.Yaw);
            right = Vector3.Normalize(Vector3.Cross(forward, up));
        }
        else if (free && move.CameraRelativeMove && move.FollowLook && entity.Has<AimComponent>() && move.ArenaCarry == 0)
        {
            CameraRelativeFree(entity, ref move, intent, up, speed, dt, ref hVel);
            forward = Forward(up, move.Yaw);
            right = Vector3.Normalize(Vector3.Cross(forward, up));
        }
        else if (free)
        {
            // Tank controls: X turns, Y drives along the facing (back slower). The local camera turns the look with X too,
            // so with FollowLook the body only chases what the mouse adds.
            if (move.ArenaCarry != 0 && (MathF.Sign(intent.Move.X) != move.ArenaCarry || MathF.Abs(intent.Move.Y) >= 0.1f)) move.ArenaCarry = 0;
            if (move.ArenaCarry != 0)
            {
                // Still holding the key that ran us off the lane: keep running that way, the body turning into the run.
                move.Yaw += Math.Clamp(LaneMath.WrapAngle(move.ArenaCarryYaw - move.Yaw), -10f * dt, 10f * dt);
                Vector3 runDir = Forward(up, move.ArenaCarryYaw);
                Vector3 carry = runDir * MathF.Abs(intent.Move.X) * speed;
                hVel = LaneMath.MoveTowards(hVel, carry, Rate(move, hVel.Length(), carry.Length()) * dt);
                forward = Forward(up, move.Yaw);
                right = Vector3.Normalize(Vector3.Cross(forward, up));
            }
            else
            {
                move.Yaw -= intent.Move.X * move.TurnRate * (MathF.PI / 180f) * dt;
                FollowLookFree(entity, ref move, intent, up, dt);
                forward = Forward(up, move.Yaw);
                right = Vector3.Normalize(Vector3.Cross(forward, up));
                float drive = intent.Move.Y >= 0f ? intent.Move.Y * speed : intent.Move.Y * move.WalkSpeed * 0.7f;
                Vector3 target = forward * drive;
                hVel = LaneMath.MoveTowards(hVel, target, Rate(move, hVel.Length(), target.Length()) * dt);
            }
        }
        else if (move.TankLaneControls)
        {
            // Tank controls on a lane: Y drives along the body's facing (back slower), an X press turns the body round.
            bool turnHeld = _laneAxisHeld.GetValueOrDefault(entity);
            if (MathF.Abs(intent.Move.X) > 0.5f && !turnHeld) move.Facing = -move.Facing;
            _laneAxisHeld[entity] = MathF.Abs(intent.Move.X) > 0.5f;

            float drive = intent.Move.Y >= 0f ? intent.Move.Y * speed : intent.Move.Y * move.WalkSpeed * 0.7f;
            float alongNow = Vector3.Dot(hVel, frame.Along);
            float along = LaneMath.MoveTowards(alongNow, drive * move.Facing, Rate(move, MathF.Abs(alongNow), MathF.Abs(drive)) * dt);
            hVel = frame.Along * along + frame.Across * Vector3.Dot(hVel, frame.Across);

            float targetYaw = YawOf(up, frame.Along * move.Facing);
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(targetYaw - move.Yaw), -12f * dt, 12f * dt);
        }
        else
        {
            // Lane: X runs along the track, Y hops lanes (edge-triggered).
            bool held = _laneAxisHeld.GetValueOrDefault(entity);
            if (MathF.Abs(intent.Move.Y) > 0.5f && !held)
            {
                int raw = move.TargetLane - MathF.Sign(intent.Move.Y); // up = away from the camera (lower lane)
                int target = frame.ClampLane(raw);
                if (target != move.TargetLane) { move.TargetLane = target; _hopSpeed[entity] = move.LaneSwitchSpeed; }
                else if (raw != target && move.Grounded)
                {
                    // Hopping past the outer lane steps off the track into the arena.
                    _sideExit.Add(entity);
                    float outward = MathF.Sign(frame.LaneOffset(raw) - frame.LaneOffset(target));
                    hVel += frame.Across * outward * move.LaneSwitchSpeed;
                }
            }
            _laneAxisHeld[entity] = MathF.Abs(intent.Move.Y) > 0.5f;

            // Facing: toward the aim (the cursor on the combat plane) when following the look, else the way we run.
            int aimFacing = move.FollowLook ? AimFacing(entity, frame, up) : 0;
            if (aimFacing != 0) move.Facing = aimFacing;
            else if (MathF.Abs(intent.Move.X) > 0.1f) move.Facing = intent.Move.X > 0f ? 1 : -1;
            float alongNow = Vector3.Dot(hVel, frame.Along);
            // Backing away from where we aim is slower.
            float laneSpeed = aimFacing != 0 && intent.Move.X * aimFacing < 0f ? MathF.Min(speed, move.WalkSpeed * 0.7f) : speed;
            float wantAlong = intent.Move.X * laneSpeed;
            float along = LaneMath.MoveTowards(alongNow, wantAlong, Rate(move, MathF.Abs(alongNow), MathF.Abs(wantAlong)) * dt);
            hVel = frame.Along * along + frame.Across * Vector3.Dot(hVel, frame.Across); // the lane glide below sets the across part

            // Face along the track (quick turn).
            float targetYaw = YawOf(up, frame.Along * move.Facing);
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(targetYaw - move.Yaw), -12f * dt, 12f * dt);
        }

        // Lane constraint: glide across to the target lane (also while airborne, unless wall-jumping off the plane).
        if (!free && move.Mode != MovementMode.WallRun && !_leftLane.GetValueOrDefault(entity))
        {
            float across = frame.Project(trackRel).Across;
            float targetAcross = frame.LaneOffset(move.TargetLane);
            float hop = _hopSpeed.TryGetValue(entity, out float hs) ? hs : move.LaneSwitchSpeed;
            float delta = targetAcross - across;
            acrossVel = Math.Clamp(delta / dt, -hop, hop);
            hVel = hVel - frame.Across * Vector3.Dot(hVel, frame.Across) + frame.Across * acrossVel;
            if (MathF.Abs(delta) < 0.01f) { move.Lane = move.TargetLane; _hopSpeed[entity] = move.LaneSwitchSpeed; }
        }

        // ------------------------------------------------------------------ jump / wall moves (Stage 4: CMJ / Running Long Jump + Coyote Time + Buffer)
        Vector3D<double> chest = pos + (up * ProbeHeight).ToDouble();
        var jumpCfg = postureCfg ?? Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent.Default;
        if (move.Grounded) move.CoyoteTime = MathF.Max(0.04f, jumpCfg.JumpCoyoteTime);
        else if (move.CoyoteTime > 0f) move.CoyoteTime = MathF.Max(0f, move.CoyoteTime - dt);

        // Advance active ground-locked JumpPhase.Takeoff -> launch impulse at peak triple extension!
        if (move.JumpPhase == JumpPhase.Takeoff)
        {
            if (!move.Grounded || move.Maneuver != Maneuver.None || move.PostureTransition != PostureTransition.None || move.LocoAction != LocomotionAction.None)
            {
                move.JumpPhase = move.Grounded ? JumpPhase.None : JumpPhase.Ascent;
                move.JumpPhaseTime = 0f;
            }
            else
            {
                move.JumpPhaseTime += dt;
                if (move.JumpPhaseTime >= MathF.Max(0.03f, move.JumpTakeoffDuration))
                {
                    // Proximal-to-distal triple extension complete -> launch upward + preserve/boost running horizontal momentum!
                    float runRatio = Math.Clamp(move.JumpTakeoffSpeed / MathF.Max(2f, move.RunSpeed), 0f, 1f);
                    float jumpUpSpd = move.JumpSpeed * float.Lerp(1.04f, 0.94f, runRatio); // Standing CMJ slightly taller UP; running long jump trades a bit of height for horizontal distance!
                    MovementManeuvers.AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * jumpUpSpd));
                    if (runRatio > 0.25f && hVel.LengthSquared() > 0.25f)
                        hVel *= 1f + 0.08f * runRatio;
                    move.Grounded = false;
                    move.CoyoteTime = 0f;
                    move.Mode = MovementMode.Airborne;
                    move.JumpPhase = JumpPhase.Ascent;
                    move.JumpPhaseTime = 0f;
                    _wallRuns.OpenJumpWindow(entity);
                }
            }
        }

        bool jumpRequested = intent.Jump || (move.BufferedJumpTime > 0f && (move.Grounded || move.CoyoteTime > 0f));
        if (jumpRequested && move.JumpPhase != JumpPhase.Takeoff)
        {
            if (move.Mode == MovementMode.WallRun)
            {
                Vector3 n = move.WallNormal;
                Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
                bool pushingIntoWall = wish.LengthSquared() > 0.04f && Vector3.Dot(Vector3.Normalize(wish), -n) > 0.50f;
                // If facing the wall (vertical run) and pushing INTO/UP the wall + Space -> upward Hail Mary Wall-Fling!
                // Otherwise -> Tic-Tac Wall Kick-Off / AC Eject!
                if (move.WallIsFront && pushingIntoWall && intent.Move.Y > 0.25f)
                {
                    hVel = tangent * 0.65f - n * 1.1f;
                    vUp = MathF.Max(move.JumpSpeed * 1.25f, 6.8f);
                    move.HailMaryTimer = 0.60f;
                    move.WallNormal = n;
                    move.Mode = MovementMode.Airborne;
                    move.JumpPhase = JumpPhase.Ascent;
                    move.JumpPhaseTime = 0f;
                    move.BufferedJumpTime = 0f;
                    move.WallRunTime = 0f;
                    _wallRuns.EndRun(entity, n);
                }
                else
                {
                    // Stage 5A Tic-Tac Wall Kick-Off + AC Predictive Eject Target Assist!
                    float kickOut = jumpCfg.TicTacKickOut > 1f ? jumpCfg.TicTacKickOut : move.WallJumpOutSpeed;
                    float kickUp = jumpCfg.TicTacKickUp > 1f ? jumpCfg.TicTacKickUp : move.WallJumpUpSpeed;
                    move.TicTacDuration = Math.Clamp(jumpCfg.TicTacDuration > 0.05f ? jumpCfg.TicTacDuration : 0.14f, 0.08f, 0.24f);
                    move.TicTacTimer = move.TicTacDuration;

                    if (ParkourScanner.TryFindEjectTarget(Core.WorldQuery, pos, up, wish, n, kickOut, kickUp, move.Gravity * MathF.Max(0.2f, move.Weight), out var eject))
                    {
                        Vector3 ejH = eject.LaunchVelocity - up * Vector3.Dot(eject.LaunchVelocity, up);
                        hVel = ejH;
                        vUp = Vector3.Dot(eject.LaunchVelocity, up);
                    }
                    else
                    {
                        hVel = n * kickOut + tangent * 0.92f;
                        vUp = kickUp;
                    }
                    move.HoldFacing = true;
                    move.Mode = MovementMode.Airborne;
                    move.JumpPhase = JumpPhase.Ascent;
                    move.JumpPhaseTime = 0f;
                    move.JumpTakeoffSpeed = hVel.Length();
                    move.BufferedJumpTime = 0f;
                    move.WallRunTime = 0f;
                    _wallRuns.EndRun(entity, n);
                    _leftLane[entity] = !free;
                }
            }
            else if (move.Grounded && move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None && !move.CrawlHeld
                && ParkourScanner.TryScanVault(Core.WorldQuery, pos, up, wish.LengthSquared() > 0.04f ? wish : forward, MathF.Max(hVel.Length(), speed * 0.65f),
                    ClimbMovementSystem.FreeHands(entity), earlyJumpPressed: true, in jumpCfg, out var vaultOnJump))
            {
                // Stage 5A Contextual Vault on Jump press approaching a rail/crate/barrier!
                StartVault(ref move, pos, MathF.Max(hVel.Length(), speed * 0.75f), in vaultOnJump);
                move.BufferedJumpTime = 0f;
                _rollWasHeld[entity] = move.Intent.Roll;
                _duckWasHeld[entity] = move.Intent.Duck;
                move.Intent.Jump = false;
                return;
            }
            else if (move.Grounded && move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None && !move.CrawlHeld
                && wish.LengthSquared() > 0.04f && TryWall(chest, Vector3.Normalize(wish), up, out var hmWall, BodyRadius + 1.35f)
                && Vector3.Dot(Vector3.Normalize(wish), -hmWall.Normal) > 0.55f
                && (hVel - hmWall.Normal * Vector3.Dot(hVel, hmWall.Normal)).Length() < move.WallRunMinSpeed)
            {
                // Hail Mary Wall-Fling Jump (runs BEFORE WallRun when pushing head-on into a wall!):
                // launches an explosive upward fling along the wall face reaching high overhead even if no ledge exists!
                Vector3 wallN = hmWall.Normal - up * Vector3.Dot(hmWall.Normal, up);
                wallN = wallN.LengthSquared() > 1e-5f ? Vector3.Normalize(wallN) : -Vector3.Normalize(wish);
                Vector3 alongWall = hVel - wallN * Vector3.Dot(hVel, wallN);
                hVel = alongWall * 0.85f - wallN * 1.15f;
                vUp = MathF.Max(move.JumpSpeed * 1.25f, 6.8f);
                move.Grounded = false;
                move.CoyoteTime = 0f;
                move.Mode = MovementMode.Airborne;
                move.JumpPhase = JumpPhase.Ascent;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffSpeed = hVel.Length();
                move.WallNormal = wallN;
                move.Yaw = YawOf(up, -wallN);
                move.HailMaryTimer = 0.62f;
                move.BufferedJumpTime = 0f;
                _wallRuns.OpenJumpWindow(entity);
            }
            else if (move.Maneuver != Maneuver.AirFlip && _wallRuns.TryWallRunStart(entity, chest, wish, forward, hVel, intent, in move, speed, out var runWall, out float into) && !_wallRuns.Spent(entity, runWall.Normal))
            {
                // A jump at a wall the body runs (or presses) toward: run on it, up it as much as the run came at it head-on.
                if (move.Grounded) vUp = MathF.Max(vUp, move.JumpSpeed * 0.75f); // the jump's own kick: even a walk scrambles a body-height up
                move.Grounded = false;
                move.CoyoteTime = 0f;
                move.JumpPhase = JumpPhase.None;
                move.BufferedJumpTime = 0f;
                _wallRuns.StartWallRun(entity, ref move, runWall.Normal, into, ref hVel, ref vUp);
            }
            else if (move.Grounded && move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None)
            {
                // Ground-locked CMJ / Running Long Jump takeoff: crisp ~0.11s gather+extension standing, ~0.068s when sprinting!
                float curSpd = hVel.Length();
                float runRatio = Math.Clamp(curSpd / MathF.Max(2f, move.RunSpeed), 0f, 1f);
                float baseDur = Math.Clamp(jumpCfg.JumpTakeoffDuration > 0.02f ? jumpCfg.JumpTakeoffDuration : 0.11f, 0.04f, 0.28f);
                move.LocoAction = LocomotionAction.None;
                move.JumpPhase = JumpPhase.Takeoff;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffDuration = float.Lerp(baseDur, baseDur * 0.62f, runRatio);
                move.JumpTakeoffSpeed = curSpd;
                move.JumpMirror = (hasLoco && entity.Get<ProceduralLocomotionComponent>().CurrentPhase < 0.5f) ? 1f : -1f;
                move.BufferedJumpTime = 0f;
            }
            else if (!move.Grounded && move.CoyoteTime > 0f && move.Maneuver == Maneuver.None)
            {
                // Coyote-time ledge jump: launch immediately so stepping off an edge never eats a Jump press!
                MovementManeuvers.AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * move.JumpSpeed));
                move.CoyoteTime = 0f;
                move.Mode = MovementMode.Airborne;
                move.JumpPhase = JumpPhase.Ascent;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffSpeed = hVel.Length();
                move.BufferedJumpTime = 0f;
                _wallRuns.OpenJumpWindow(entity);
            }
        }
        else if (move.Mode == MovementMode.Airborne && move.Maneuver != Maneuver.AirFlip && _wallRuns.HasJumpWindow(entity) && !_wallRuns.OnCooldown(entity)
                 && _wallRuns.TryWallRunStart(entity, chest, wish, forward, hVel, intent, in move, speed, out var lateWall, out float lateInto) && !_wallRuns.Spent(entity, lateWall.Normal))
        {
            // The jump was pressed a few steps short of the wall: take the wall as the body reaches it, from any angle.
            _wallRuns.CloseJumpWindow(entity);
            _wallRuns.StartWallRun(entity, ref move, lateWall.Normal, lateInto, ref hVel, ref vUp);
        }

        // Mid air roll a wall is not run on: it is hit (a crash, below). Only player/local characters probe side wall-runs.
        if (!entity.Has<Asswipe.Shared.Components.AI.AiComponent>() && (move.PlayerControlled || entity.Has<PredictedLocallyComponent>()) &&
            move.Mode == MovementMode.Airborne && move.Maneuver != Maneuver.AirFlip && !_wallRuns.OnCooldown(entity) && hVel.Length() >= move.WallRunMinSpeed)
        {
            // Side wall run: moving fast, roughly parallel to a wall within reach.
            Vector3 dir = Vector3.Normalize(hVel);
            Vector3 side = Vector3.Normalize(Vector3.Cross(dir, up));
            foreach (var probe in new[] { side, -side, dir })
            {
                if (!TryWall(chest, probe, up, out var wall)) continue;
                if (MathF.Abs(Vector3.Dot(dir, wall.Normal)) > 0.6f) continue; // glancing: head-on runs need a jump press
                if (_wallRuns.Spent(entity, wall.Normal)) continue; // this run already ended on it
                _wallRuns.StartWallRun(entity, ref move, wall.Normal, MathF.Max(0f, Vector3.Dot(hVel, -wall.Normal)), ref hVel, ref vUp);
                break;
            }
        }

        // Contextual automatic vault while sprinting directly toward a waist/chest-high obstacle (AC free-run flow!).
        bool isLocalRunner = !entity.Has<Asswipe.Shared.Components.AI.AiComponent>() && (move.PlayerControlled || entity.Has<PredictedLocallyComponent>());
        if (isLocalRunner && move.Grounded && intent.Run && move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None
            && move.LocoAction == LocomotionAction.None && !move.CrawlHeld && move.Handstand == HandstandPhase.None
            && move.JumpPhase == JumpPhase.None && hVel.LengthSquared() >= 3.2f * 3.2f
            && ParkourScanner.TryScanVault(Core.WorldQuery, pos, up, hVel, hVel.Length(), ClimbMovementSystem.FreeHands(entity), earlyJumpPressed: false, in jumpCfg, out var autoVault))
        {
            StartVault(ref move, pos, hVel.Length(), in autoVault);
            _rollWasHeld[entity] = move.Intent.Roll;
            _duckWasHeld[entity] = move.Intent.Duck;
            move.Intent.Jump = false;
            return;
        }

        // Stage 5B Contextual Pole Catch (airborne horizontal swing bar OR jumping/sprinting past vertical corner pole)
        if (isLocalRunner && move.PoleCooldown <= 0f && move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None
            && move.LocoAction == LocomotionAction.None && !move.CrawlHeld
            && (move.Mode == MovementMode.Airborne || (move.Grounded && intent.Jump))
            && ParkourScanner.TryScanPole(Core.WorldQuery, pos, up, wish.LengthSquared() > 0.04f ? wish : forward, hVel, move.Grounded, out var poleCand))
        {
            StartPoleSwing(ref move, pos, up, hVel, vUp, in poleCand);
            _rollWasHeld[entity] = move.Intent.Roll;
            _duckWasHeld[entity] = move.Intent.Duck;
            move.Intent.Jump = false;
            return;
        }

        // Contextual AC-style Ledge Grab: automatic when airborne, Hail Mary flinging, or vertical wall-running INTO a ledge,
        // STRICTLY preserving context so horizontal wall-runs along a wall/beam NEVER hijack into a grab unless pushing inward or holding Grip!
        bool autoLedgeEligible = !move.Grounded && move.LedgeGrab && move.Maneuver == Maneuver.None && !_ledges.OnCooldown(entity)
            && (move.Mode == MovementMode.Airborne || move.HailMaryTimer > 0f || (move.Mode == MovementMode.WallRun && (move.WallIsFront || intent.Grip)));
        if (autoLedgeEligible)
        {
            Vector3 toward = move.Mode == MovementMode.WallRun || move.HailMaryTimer > 0f
                ? (move.WallNormal.LengthSquared() > 1e-4f ? -move.WallNormal : forward)
                : (wish.LengthSquared() > 0.04f ? Vector3.Normalize(wish) : forward);
            if (Vector3.Dot(hVel, toward) > -0.8f && _ledges.TryLedge(entity, pos, up, toward, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist))
            {
                bool preserveTangential = !intent.Grip && move.HailMaryTimer <= 0f && ParkourScanner.ShouldPreserveTangentialRun(wish, hVel, ledgeNormal, up);
                bool pushingInto = intent.Grip || move.HailMaryTimer > 0f || LedgeMovementSystem.PushesUp(intent, wish, -ledgeNormal)
                    || (vUp < 2.5f && Vector3.Dot(toward, -ledgeNormal) > 0.42f);
                if (!preserveTangential && pushingInto && (top >= move.HangHeight - 0.55f || LedgeMovementSystem.PushesUp(intent, wish, -ledgeNormal)))
                {
                    move.HailMaryTimer = 0f;
                    _ledges.GrabLedge(entity, ref move, ref pos, up, top, ledgeNormal, ledgeDist, LedgeMovementSystem.PushesUp(intent, wish, -ledgeNormal));
                    transform.Position = pos;
                    transform.Rotation = Orientation(up, move.Yaw);
                    if (hasLoco) { ref var l = ref entity.Get<ProceduralLocomotionComponent>(); l.MoveSpeed = 0f; l.PendingTravel = 0f; l.CycleLengthOverride = 0f; }
                    _rollWasHeld[entity] = move.Intent.Roll;
                    _duckWasHeld[entity] = move.Intent.Duck;
                    move.Intent.Jump = false;
                    return;
                }
            }
        }

        float gravityScale = 1f;
        if (move.Mode == MovementMode.WallRun)
        {
            move.WallRunTime += dt;
            Vector3 n = move.WallNormal;
            bool stillOnWall = TryWall(chest, -n, up, out var wall, BodyRadius + 0.9f) && Vector3.Dot(wall.Normal, n) > 0.8f;
            Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
            Vector3 tangentBefore = tangent;
            // Track which side of the runner the wall sits on (+1 = right, -1 = left) & stride distance for procedural wall-run/scramble!
            Vector3 runFwd = tangent.LengthSquared() > 0.04f ? Vector3.Normalize(tangent) : forward;
            Vector3 runRight = Vector3.Cross(runFwd, up);
            if (runRight.LengthSquared() > 1e-4f)
                move.WallSide = Vector3.Dot(Vector3.Normalize(runRight), -n) >= 0f ? 1f : -1f;
            move.WallRunTravel += MathF.Sqrt(tangent.LengthSquared() + MathF.Max(0f, vUp) * MathF.Max(0f, vUp)) * dt;
            // The run lives on its momentum, not a timer: nothing on the wall adds speed. The wall drags on the run
            // (WallRunFriction), gravity pulls on it, and it comes off once it has run out of speed.
            float planeSpeed = MathF.Sqrt(tangent.LengthSquared() + vUp * vUp);
            // Steering: the keys bend the run along the wall (left or right), so a climb can turn into a diagonal run. They
            // only turn the speed the run already has (or brake it); they never add to it.
            Vector3 wishAlong = wish - n * Vector3.Dot(wish, n);
            if (wishAlong.LengthSquared() > 0.04f)
            {
                tangent += wishAlong * ((move.WallIsFront ? 3f : 4f) * dt);
                float steered = MathF.Sqrt(tangent.LengthSquared() + vUp * vUp);
                if (steered > planeSpeed && steered > 1e-4f)
                {
                    float k = planeSpeed / steered;
                    tangent *= k;
                    if (vUp > 0f) vUp *= k;
                }
            }
            // Friction along the wall: the run slows steadily, so a faster entry runs further.
            float along = tangent.Length();
            if (along > 1e-4f) tangent *= MathF.Max(0f, along - move.WallRunFriction * dt) / along;
            WallRunMovementSystem.UpdateWallDirection(ref move, tangent, vUp);
            // The lean along the wall reads only what drag and steering did (not the redirect as the run caught the wall).
            Vector3 change = tangent - tangentBefore;
            move.GroundPush = (change - up * Vector3.Dot(change, up)) / dt;
            move.HasGroundPush = true;
            // The wall only holds the body up while it is moving fast along it: full from 1.5x WallRunMinSpeed, none at 0.5x.
            float carried = MathF.Sqrt(tangent.LengthSquared() + MathF.Max(0f, vUp) * MathF.Max(0f, vUp)); // speed along and up it
            float hold = Math.Clamp((carried - move.WallRunMinSpeed * 0.5f) / MathF.Max(0.1f, move.WallRunMinSpeed), 0f, 1f);
            hold = hold * hold * (3f - 2f * hold);
            move.WallHold = hold;
            // Out of momentum: too slow along the wall (and not still carried up it), or sliding down it.
            bool tooSlow = !move.WallIsFront && tangent.Length() < move.WallRunMinSpeed * 0.5f && vUp < 1f;
            bool falling = !move.WallIsFront && vUp < -2.5f;
            if (!stillOnWall || (move.WallIsFront && vUp <= 0f) || tooSlow || falling)
            {
                if (move.WallIsFront && stillOnWall)
                {
                    // Out of momentum going up: let go and drop, pushed just clear of the face, still facing it. (It used
                    // to kick off backwards and snap round to face away: a jump in the motion.) A ledge in reach is still
                    // caught on the way down; Space on the wall is the deliberate kick-off.
                    hVel = n * 1.2f + tangent * 0.5f;
                    vUp = MathF.Min(vUp, 0f);
                }
                else hVel = tangent + n * 0.8f; // peel off the wall
                move.HoldFacing = true; // off the wall the body keeps the facing it ran with until it lands
                move.Mode = MovementMode.Airborne;
                _wallRuns.EndRun(entity, n);
            }
            else
            {
                // Lighter on a run along the wall, heavier going straight up it, anything between a blend.
                gravityScale = float.Lerp(move.WallRunGravityScale, move.WallClimbGravityScale, move.WallVertical);
                // As the run slows the hold goes: gravity eases back to full and the run sags down the wall until it comes off.
                if (!move.WallIsFront)
                {
                    gravityScale = float.Lerp(1f, gravityScale, hold);
                    // A fast run barely sinks (feet pushing on the wall); a slow one is let slide until it is falling and
                    // comes off. So the run's length comes from its speed, never from how long it has been on the wall.
                    vUp = MathF.Max(vUp, float.Lerp(-4f, -0.4f, hold));
                }
                // On the wall plane, held at the run distance (the feet reach the wall below the body).
                float err = wall.Distance - move.WallRunDistance;
                hVel = tangent - n * Math.Clamp(err * 6f, -1.8f, 1.8f); // eased in from where the run caught the wall
                // Facing blends with the run's angle on the wall: straight up faces the wall, straight along faces along
                // it, a diagonal run in between by the same fraction (WallVertical: 0 along .. 1 up). No switch at a
                // front/side threshold: it used to snap from one to the other.
                float faceWall = tangent.LengthSquared() < 0.04f ? 1f : Math.Clamp(move.WallVertical, 0f, 1f);
                float yawAlong = tangent.LengthSquared() > 1e-4f ? YawOf(up, tangent) : YawOf(up, -n);
                float yawWall = YawOf(up, -n);
                float targetYaw = yawAlong + LaneMath.WrapAngle(yawWall - yawAlong) * faceWall;
                // Eased, not a fixed-rate snap: fast enough to follow the run, never a jump in one frame.
                float yawDelta = LaneMath.WrapAngle(targetYaw - move.Yaw) * MathF.Min(1f, 6f * dt);
                move.Yaw += Math.Clamp(yawDelta, -3f * dt, 3f * dt);
            }
        }

        // Off balance (BalanceSystem): a recovery step carries the feet under the centre of mass, whatever the keys say.
        if (move.RecoverWeight > 0f && move.Grounded && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane)
        {
            Vector3 step = move.RecoverVelocity - up * Vector3.Dot(move.RecoverVelocity, up);
            hVel = Vector3.Lerp(hVel, step, Math.Clamp(move.RecoverWeight, 0f, 1f) * MathF.Min(1f, 14f * dt));
        }
        // Clinched (ClinchSystem): eased toward the offset the clinch holds, to the side of the opponent.
        if (move.ClinchShift.LengthSquared() > 1e-6f && move.Grounded && move.Maneuver == Maneuver.None)
            pos += ((move.ClinchShift - up * Vector3.Dot(move.ClinchShift, up)) * MathF.Min(1f, 6f * dt)).ToDouble();
        // ------------------------------------------------------------------ integrate
        // Apply once after input acceleration so braking cannot erase a light hit before it moves the body.
        hVel += move.PendingHitVelocity - up * Vector3.Dot(move.PendingHitVelocity, up);
        hVel += entity.Get<BodyUpComponent>().Drift;
        move.PendingHitVelocity = Vector3.Zero;
        if (!move.Grounded || move.Mode is MovementMode.Airborne or MovementMode.WallRun)
            vUp -= move.Gravity * move.Weight * gravityScale * dt;

        move.ClearanceHeight = ComputeClearanceHeight(in move);
        bool isPlayer = !entity.Has<Asswipe.Shared.Components.AI.AiComponent>() && (move.PlayerControlled || entity.Has<PredictedLocallyComponent>());
        bool blockedByWall = false;
        bool stationaryGrounded = move.Grounded && move.Maneuver == Maneuver.None && hVel.LengthSquared() < 0.0025f && wish.LengthSquared() < 0.0025f;
        if (move.Mode != MovementMode.WallRun && !stationaryGrounded)
        {
            long tW = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3 before = hVel;
            hVel = CollideWalls(pos, up, hVel, dt, move.WallClearance, move.StepHeight, move.ClearanceHeight, isPlayer);
            ProfWallsMs += System.Diagnostics.Stopwatch.GetElapsedTime(tW).TotalMilliseconds;
            // Pushing into a wall that stops the body is not a push it can lean into.
            Vector3 stopped = before - hVel;
            blockedByWall = stopped.LengthSquared() > 0.12f;
            if (move.HasGroundPush && stopped.LengthSquared() > 1e-8f)
            {
                Vector3 into = Vector3.Normalize(stopped);
                move.GroundPush -= into * MathF.Max(0f, Vector3.Dot(move.GroundPush, into));
            }
            // Stage 5D Oblique Impact Trauma & Ragdoll Gate: decomposes v_n, v_t, and incidence angle alpha so glancing scrapes
            // deflect smoothly while steep/fast slams or mid-air/flip impacts deal anatomical trauma & ragdoll!
            float lost = (before - hVel).Length();
            bool flipping = move.Maneuver == Maneuver.AirFlip && !move.Grounded;
            if (move.CrashSpeed > 0f && (flipping ? lost > 0.05f : lost > 0.30f))
            {
                Vector3 taken = before - hVel;
                Vector3 surfNormal = taken.LengthSquared() > 1e-8f ? -Vector3.Normalize(taken) : Vector3.UnitZ;
                Vector3 fullInVel = before + up * vUp;
                var impact = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
                {
                    RelativeVelocity = fullInVel,
                    SurfaceNormal = surfNormal,
                    Up = up,
                    ActiveParkourRoll = move.Maneuver == Maneuver.Roll,
                    FeetFirstPrepared = false,
                    HeadFirstExposed = flipping || (move.Maneuver == Maneuver.Roll && move.RollStyle == RollStyle.DiveLeap) || move.LocoAction == LocomotionAction.DolphinDive,
                    HandFirstOutstretched = move.Mode == MovementMode.Vault,
                    ShinClipObstacle = false,
                    SurfaceHardness = 1.0f,
                });

                if (impact.WoundDamage > 0.5f)
                    WoundWork.Hurt(entity, "bruise", impact.PrimaryLimb, impact.WoundDamage, impact.TargetBone);

                if (impact.TriggersRagdoll || (flipping && lost > 0.05f))
                {
                    move.Crashed = true;
                    move.CrashVelocity = impact.PostImpactVelocity;
                    move.CrashNormal = surfNormal;
                    move.CrashImpactVelocity = fullInVel;
                }
                else if (impact.Outcome == ImpactOutcome.StaggerBounce)
                {
                    // Bad-angle moderate hit: knock speed back without instant ragdoll!
                    hVel = impact.PostImpactVelocity - up * Vector3.Dot(impact.PostImpactVelocity, up);
                }
            }
        }
        // Automatic 4-point Scramble/Bracing engagement on buggies, trusses, narrow opposing walls, and ladders.
        // Run every frame for the player; for AI only when blocked by an obstacle (staggered every 8 frames) so 300 running soldiers don't fire 600 probes/frame.
        bool checkScramble = isPlayer
            ? (blockedByWall || wish.LengthSquared() > 0.04f || !move.Grounded)
            : (blockedByWall && ((entity.Id + _moveFrame) & 7) == 0);
        // Never let auto-scramble hijack a deliberate crawl, righting transition, MGSV slide/dive, or tangential beam/wall run!
        if (checkScramble &&
            move.Maneuver == Maneuver.None && move.PostureTransition == PostureTransition.None && move.LocoAction == LocomotionAction.None
            && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Airborne)
        {
            bool hasFrontWall = TryWall(pos + (up * 0.65f).ToDouble(), wish.LengthSquared() > 0.04f ? wish : forward, up, out var scrWall, BodyRadius + 0.55f);
            bool preserveRun = hasFrontWall && !blockedByWall && ParkourScanner.ShouldPreserveTangentialRun(wish, hVel, scrWall.Normal, up);
            bool pushingObstacle = blockedByWall || (hasFrontWall && !preserveRun && wish.LengthSquared() > 0.09f);
            if (!preserveRun && _scrambles.TryAutoEngage(entity, ref move, pos, up, forward, wish, pushingObstacle, out _))
            {
                transform.Position = pos;
                _rollWasHeld[entity] = move.Intent.Roll;
                move.Intent.Jump = false;
                return;
            }
        }
        Vector3 pull = free && !move.VelocityFacing && move.Grounded && move.Maneuver == Maneuver.None && !_sideExit.Contains(entity) ? _lanes.LanePull(pos, hVel) : Vector3.Zero;
        // The wind makes the feet slip. Magnetic boots don't (during a Roll, wind/stream already accelerated hVel directly!).
        if (move.Grounded && move.Maneuver != Maneuver.Roll && _wind.Field.Any && !entity.Get<BodyUpComponent>().Held)
            pull += Upright.Level(_wind.Field.PushAt(pos + (up * _gravity.Rules.CenterHeight).ToDouble(), hVel), up) * _wind.Rules.Slip;
        // So does the air that an open car or ship drives through.
        if (move.Grounded && move.Maneuver != Maneuver.Roll && !entity.Get<BodyUpComponent>().Held)
            pull += Upright.Level(_stream.PushAt(pos + (up * _gravity.Rules.CenterHeight).ToDouble(), hVel), up) * _wind.Rules.Slip;
        pos += ((hVel + pull) * dt + up * (vUp * dt)).ToDouble();
        // Depenetrate: full 32-ray every frame for player; for AI use lightweight 4-ray single-pass (every 4 frames if blocked/airborne, every 16 frames when unblocked grounded).
        bool runDepenetrate = move.Mode != MovementMode.WallRun && (isPlayer
            || ((!move.Grounded || blockedByWall) && ((entity.Id + _moveFrame) & 3) == 0)
            || (hVel.LengthSquared() > 0.01f && ((entity.Id + _moveFrame) & 15) == 0));
        if (runDepenetrate)
        {
            long tD = System.Diagnostics.Stopwatch.GetTimestamp();
            pos = Depenetrate(pos, up, move.WallClearance, move.StepHeight, move.ClearanceHeight, ref hVel, fullDetail: isPlayer);
            ProfDepenMs += System.Diagnostics.Stopwatch.GetElapsedTime(tD).TotalMilliseconds;
        }

        // Ground: speed-scaled front/center/back height sampling so the CoM glides smoothly over stairs and uneven floors.
        long tG = System.Diagnostics.Stopwatch.GetTimestamp();
        bool wasGrounded = move.Grounded;
        float fallSpeed = MathF.Max(0f, -vUp);
        float probeStart = move.StepHeight + 0.5f;
        var probeOrigin = pos + (up * probeStart).ToDouble();
        Vector3 groundNormal = up;
        // Stationary grounded characters only need a ground heartbeat every 4 frames (cuts 300-player ground raycasts by 75%!)
        bool skipStationaryGround = stationaryGrounded && MathF.Abs(vUp) < 0.02f && ((entity.Id + _moveFrame) & 3) != 0;
        if (!skipStationaryGround && Core.WorldQuery.RaycastWorld(probeOrigin, -up, probeStart + GroundSearch, out var ground))
        {
            if (ground.Normal.LengthSquared() > 1e-6f) groundNormal = ground.Normal;
            float centerHeight = probeStart - ground.Distance; // + = feet below the surface
            float height = centerHeight;

            // Sample front and back heights along travel direction on uneven ground/stairs; skip on flat terrain or non-step AI frames!
            float hSpeed = hVel.Length();
            bool flatGround = MathF.Abs(centerHeight) < 0.025f && Vector3.Dot(groundNormal, up) > 0.985f;
            if (wasGrounded && vUp <= 0.1f && !flatGround && (isPlayer || ((entity.Id + _moveFrame) & 3) == 0)
                && centerHeight >= -move.StepHeight && centerHeight <= move.StepHeight + 0.05f)
            {
                Vector3 travelDir = hSpeed > 0.2f ? hVel / hSpeed : Forward(up, move.Yaw);
                float sampleDist = Math.Clamp(0.24f + hSpeed * 0.08f, 0.24f, 0.72f);
                float maxDelta = move.StepHeight + 0.15f;
                float sumH = centerHeight * 0.50f;
                float sumW = 0.50f;
                Vector3 sumN = groundNormal * 0.50f;

                if (Core.WorldQuery.RaycastWorld(probeOrigin + (travelDir * sampleDist).ToDouble(), -up, probeStart + move.StepHeight + 0.35f, out var frontHit)
                    && Vector3.Dot(frontHit.Normal, up) > 0.55f)
                {
                    float fh = probeStart - frontHit.Distance;
                    if (MathF.Abs(fh - centerHeight) <= maxDelta)
                    {
                        sumH += fh * 0.25f;
                        sumW += 0.25f;
                        sumN += frontHit.Normal * 0.25f;
                    }
                }
                if (Core.WorldQuery.RaycastWorld(probeOrigin - (travelDir * sampleDist).ToDouble(), -up, probeStart + move.StepHeight + 0.35f, out var backHit)
                    && Vector3.Dot(backHit.Normal, up) > 0.55f)
                {
                    float bh = probeStart - backHit.Distance;
                    if (MathF.Abs(bh - centerHeight) <= maxDelta)
                    {
                        sumH += bh * 0.25f;
                        sumW += 0.25f;
                        sumN += backHit.Normal * 0.25f;
                    }
                }

                float avgHeight = sumH / sumW;
                // Keep feet from sinking deeply into the actual step directly underneath while smoothing stair climbs/descents.
                height = MathF.Max(avgHeight, centerHeight - 0.08f);
                if (sumN.LengthSquared() > 1e-6f) groundNormal = Vector3.Normalize(sumN);
            }

            float snap = wasGrounded && vUp <= 0.1f ? move.StepHeight : 0.02f;
            if (height >= -snap && vUp <= 0.1f && height <= move.StepHeight + 0.05f)
            {
                // Smooth stair transitions gently when already grounded; snap immediately on landing or penetration.
                float apply = wasGrounded && height < centerHeight + 0.02f ? height : (wasGrounded ? height * MathF.Min(1f, 22f * dt) : height);
                if (wasGrounded && centerHeight > apply) apply = MathF.Max(apply, centerHeight - 0.06f);
                pos += (up * apply).ToDouble();
                vUp = 0f;
                move.Grounded = true;
            }
            else if (height > move.StepHeight + 0.05f && vUp <= 0f && !wasGrounded)
            {
                // Fell into geometry faster than the step snap: put the feet on top.
                pos += (up * height).ToDouble();
                vUp = 0f;
                move.Grounded = true;
            }
            else
            {
                move.Grounded = false;
            }
        }
        else if (!skipStationaryGround)
        {
            // Off the edge of the world: keep falling (FallSystem turns a long fall into a flailing ragdoll).
            move.Grounded = false;
        }
        move.GroundNormal = move.Grounded ? groundNormal : up;
        // Advance the roll's dive-leap / hand-catch / shoulder-roll / gymnast hand-push state from post-collision hVel!
        if (move.Maneuver == Maneuver.Roll && move.Grounded)
        {
            Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent? motionCfg = entity.Has<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>()
                ? entity.Get<Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent>() : null;
            MovementManeuvers.AdvanceRollFromVelocity(ref move, hVel, rollSlopeAccel, forward, right, dt, motionCfg);
            if (move.RollStyle == RollStyle.HandPushLeap && move.RollSubPhase < 0.05f && hVel.LengthSquared() > 1e-4f)
            {
                float boost = Math.Clamp(motionCfg?.HandPushForwardBoost ?? 1.15f, 0.9f, 1.8f);
                hVel = Vector3.Normalize(hVel) * MathF.Min(MathF.Max(hVel.Length() * boost, 3.8f), move.RollMaxSpeed * 2.0f);
            }
        }

        ProfGroundMs += System.Diagnostics.Stopwatch.GetElapsedTime(tG).TotalMilliseconds;
        move.FallTime = !move.Grounded && vUp < -1f ? move.FallTime + dt : move.Grounded ? 0f : move.FallTime;
        if (move.Grounded) { _wallRuns.ClearSpent(entity); move.HoldFacing = false; }
        if (move.Mode is MovementMode.WallRun or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb or MovementMode.Scramble) move.HoldFacing = false;

        if (move.Grounded && !wasGrounded && move.Maneuver == Maneuver.AirFlip && move.AirRollLandingCrashes && !move.FlipFromRoll
            && move.RollAngle < 358f && move.CrashSpeed > 0f)
        {
            // An air roll into the ground: keep Maneuver.AirFlip intact for FallSystem so it can transfer the flip's
            // exact spin angular velocity and tucked pose into the ragdoll without popping into a ground roll first.
            move.Crashed = true;
            move.CrashNormal = groundNormal;
            move.CrashImpactVelocity = hVel - up * fallSpeed;
            move.CrashVelocity = hVel * 0.7f + groundNormal * SurfaceRebound.Speed(-Vector3.Dot(move.CrashImpactVelocity, groundNormal));
        }
        else if (move.Grounded && !wasGrounded && move.Maneuver == Maneuver.AirFlip)
        {
            // Touched down mid-flip: finish the turn as a ground roll from the angle it has reached (even the last few
            // degrees: with the slower 0.9 s flip a landing near the end is common, and ending there snapped it upright).
            if (move.RollAngle < 358f)
            {
                float angle = MathF.Max(0f, move.RollAngle);
                MovementManeuvers.StartRoll(ref move, move.ManeuverDirection, MathF.Max(hVel.Length(), move.RollMinSpeed), forward, right, fromCrouch: false);
                move.RollPhase = MovementManeuvers.InverseRollCurve(angle / 360f, move.RollEase);
                move.RollAngle = angle;
            }
            else MovementManeuvers.EndManeuver(ref move);
        }
        if (move.Grounded && !wasGrounded)
        {
            // Automatic Parkour Landing Roll (Auto-Roll): disperses heavy downward impact (5.6..12.2 m/s) into a shoulder roll!
            bool autoRolled = false;
            if (fallSpeed >= 5.6f && fallSpeed < 12.2f && move.Maneuver == Maneuver.None && !move.CrawlHeld
                && move.PostureTransition == PostureTransition.None && move.LocoAction != LocomotionAction.DolphinDive && !move.Crashed)
            {
                Vector3 rollDir = hVel.LengthSquared() > 0.25f ? Vector3.Normalize(hVel) : (wish.LengthSquared() > 0.04f ? Vector3.Normalize(wish) : forward);
                float rollSpd = MathF.Max(hVel.Length(), MathF.Max(move.RollMinSpeed, 3.8f + (fallSpeed - 5.6f) * 0.35f));
                MovementManeuvers.StartRoll(ref move, rollDir, rollSpd, forward, right, fromCrouch: false);
                move.RollStyle = RollStyle.HandCatch;
                move.RollSubPhase = 0f;
                hVel = rollDir * rollSpd;
                autoRolled = true;
            }

            // Stage 5D Oblique Ground Landing Trauma Gate (Auto-Roll / Parkour Roll ~42% GRF dispersion vs catastrophic drop!)
            if (fallSpeed > 6.5f && !move.Crashed)
            {
                bool rollingTouchdown = autoRolled || move.Maneuver == Maneuver.Roll || move.BufferedDiveTime > 0f;
                var landImpact = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
                {
                    RelativeVelocity = hVel - up * fallSpeed,
                    SurfaceNormal = groundNormal,
                    Up = up,
                    ActiveParkourRoll = rollingTouchdown,
                    FeetFirstPrepared = move.Maneuver != Maneuver.AirFlip && move.LocoAction != LocomotionAction.DolphinDive,
                    HeadFirstExposed = move.Maneuver == Maneuver.AirFlip,
                    HandFirstOutstretched = move.LocoAction == LocomotionAction.DolphinDive,
                    SurfaceHardness = 1.0f,
                });
                if (landImpact.WoundDamage > 0.5f)
                {
                    if (landImpact.BothLegs)
                    {
                        WoundWork.Hurt(entity, "bruise", Limb.LegL, landImpact.WoundDamage * 0.65f);
                        WoundWork.Hurt(entity, "bruise", Limb.LegR, landImpact.WoundDamage * 0.65f);
                    }
                    else
                    {
                        WoundWork.Hurt(entity, "bruise", landImpact.PrimaryLimb, landImpact.WoundDamage, landImpact.TargetBone);
                    }
                }
                if (landImpact.TriggersRagdoll && move.CrashSpeed > 0f)
                {
                    move.Crashed = true;
                    move.CrashNormal = groundNormal;
                    move.CrashImpactVelocity = hVel - up * fallSpeed;
                    move.CrashVelocity = landImpact.PostImpactVelocity;
                }
            }

            // Landing: eccentric shock absorption across ankle -> knee -> hip + unified crouch spring!
            move.CrouchVelocity += fallSpeed * move.LandingCompression;
            if (move.Maneuver == Maneuver.None && fallSpeed > 1.25f)
            {
                move.JumpPhase = JumpPhase.Landing;
                move.JumpPhaseTime = 0f;
                move.JumpImpactSpeed = fallSpeed;
            }
            else
            {
                move.JumpPhase = JumpPhase.None;
                move.JumpPhaseTime = 0f;
            }
        }
        else if (!move.Grounded && move.Mode == MovementMode.Airborne && move.Maneuver == Maneuver.None)
        {
            // Continuous airborne jump phase classification from live vertical velocity (also covers walking off ledges!)
            var nextPhase = vUp > 1.35f ? JumpPhase.Ascent : (vUp < -1.35f ? JumpPhase.Descent : JumpPhase.Apex);
            if (move.JumpPhase != nextPhase)
            {
                move.JumpPhase = nextPhase;
                move.JumpPhaseTime = 0f;
            }
            else
            {
                move.JumpPhaseTime += dt;
            }
        }
        else if (move.Grounded && move.JumpPhase == JumpPhase.Landing)
        {
            move.JumpPhaseTime += dt;
            float landDur = Math.Clamp(jumpCfg.JumpLandingDuration > 0.05f ? jumpCfg.JumpLandingDuration : 0.22f, 0.10f, 0.50f);
            // MGSV responsiveness: landing absorption finishes cleanly and NEVER blocks running or diving!
            if (move.JumpPhaseTime >= landDur || move.LocoAction != LocomotionAction.None || move.Maneuver != Maneuver.None)
            {
                move.JumpPhase = JumpPhase.None;
                move.JumpPhaseTime = 0f;
            }
        }
        else if (move.Grounded && move.JumpPhase is JumpPhase.Ascent or JumpPhase.Apex or JumpPhase.Descent)
        {
            move.JumpPhase = JumpPhase.None;
            move.JumpPhaseTime = 0f;
        }
        MovementManeuvers.StepManeuver(ref move, dt);

        // Automatic headroom & tight-space probes: every frame for player/crawling; for AI check 1 ceiling ray every 32 frames (and only probe tight-space if overhead/wall blocked).
        if (isPlayer || move.CrawlHeld || move.Mode == MovementMode.Crawl || ((entity.Id + _moveFrame) & 31) == 0)
        {
            long tH = System.Diagnostics.Stopwatch.GetTimestamp();
            bool lowStandCeiling = !HasHeadroom(pos, up, 1.55f);
            bool lowCrawlCeiling = lowStandCeiling && !HasHeadroom(pos, up, 1.05f);
            if (move.Maneuver == Maneuver.None)
            {
                if (lowCrawlCeiling)
                {
                    move.CrawlHeld = true;
                    move.Mode = MovementMode.Crawl;
                    move.Crouch = 1f;
                }
                else if (move.CrawlHeld && !move.CrawlManual && !intent.Duck)
                {
                    move.CrawlHeld = false;
                    move.CrawlSupine = false;
                    if (move.Mode == MovementMode.Crawl) move.Mode = MovementMode.Free;
                }
                if (lowStandCeiling) move.Crouch = MathF.Max(move.Crouch, 0.85f);
            }
            Vector3 rightAxis = Vector3.Cross(forward, up);
            rightAxis = rightAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(rightAxis) : Vector3.UnitX;
            move.WeaponTucked = move.Mode is MovementMode.Crawl or MovementMode.Scramble
                || move.CrawlHeld
                || lowStandCeiling
                || ((isPlayer || blockedByWall) && IsTightSpace(pos, up, rightAxis));
            ProfHeadMs += System.Diagnostics.Stopwatch.GetElapsedTime(tH).TotalMilliseconds;
        }
        move.ClearanceHeight = ComputeClearanceHeight(in move);
        MovementManeuvers.StepCrouch(ref move, intent, dt);

        if (move.Grounded)
        {
            if (move.CrawlHeld && move.Maneuver == Maneuver.None)
                move.Mode = MovementMode.Crawl;
            else
                move.Mode = free ? MovementMode.Free : MovementMode.Lane;
            if (_leftLane.GetValueOrDefault(entity) && trackIndex >= 0)
            {
                _leftLane[entity] = false;
                var rel = (pos - _lanes.TrackAt(trackIndex).Origin).ToFloat();
                move.TargetLane = move.Lane = frame.NearestLane(frame.Project(rel).Across);
                _hopSpeed[entity] = move.LaneSwitchSpeed;
            }
            move.WallRunTime = 0f;
        }
        else if (move.Mode is MovementMode.Lane or MovementMode.Free)
        {
            move.Mode = MovementMode.Airborne;
        }

        if (!free && trackIndex >= 0 && frame.Track.HalfLength > 0f)
        {
            // Track ends: a Block end stops the character; an Arena end lets it walk off (next step releases it into free movement).
            var rel = (pos - _lanes.TrackAt(trackIndex).Origin).ToFloat();
            float along = Vector3.Dot(rel, frame.Along);
            var ends = _lanes.TrackEnds(trackIndex);
            float lo = ends.Min == LaneEndMode.Arena ? float.NegativeInfinity : -frame.Track.HalfLength;
            float hi = ends.Max == LaneEndMode.Arena ? float.PositiveInfinity : frame.Track.HalfLength;
            float clamped = Math.Clamp(along, lo, hi);
            if (clamped != along) { pos += (frame.Along * (clamped - along)).ToDouble(); hVel -= frame.Along * Vector3.Dot(hVel, frame.Along); }
        }

        // Woozy (KnockoutSystem): the feet go where the sway takes them, trying to stay under the body, more than where the keys say.
        if (move.Woozy > 0f && move.Grounded && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane)
        {
            Vector3 stumble = move.StumbleVelocity - up * Vector3.Dot(move.StumbleVelocity, up);
            hVel = Vector3.Lerp(hVel, stumble, Math.Clamp(move.Woozy, 0f, 1f) * MathF.Min(1f, 12f * dt));
        }
        move.Velocity = hVel + up * vUp;
        if (free && move.Mode is not (MovementMode.WallRun or MovementMode.Crawl)) move.Mode = move.Grounded ? MovementMode.Free : MovementMode.Airborne;
        if (!move.Grounded && move.CrawlHeld) { move.CrawlHeld = false; move.CrawlManual = false; move.CrawlSupine = false; }

        if (move.PostureTransition != PostureTransition.None)
        {
            // Keep CrawlWeight / CrawlSupineBlend coherent with active whole-body transitions for downstream readers
            move.CrawlWeight = move.PostureTransition switch
            {
                PostureTransition.StandToProne or PostureTransition.StandToSupine => move.PosturePhase,
                PostureTransition.ProneToStand or PostureTransition.SupineToStand => 1f - move.PosturePhase,
                _ => 1f,
            };
            move.CrawlSupineBlend = move.PostureTransition switch
            {
                PostureTransition.ProneToSupine => move.PosturePhase,
                PostureTransition.SupineToProne => 1f - move.PosturePhase,
                PostureTransition.StandToSupine or PostureTransition.SupineToStand => 1f,
                _ => 0f,
            };
        }
        else
        {
            float crawlTarget = (move.CrawlHeld || move.Mode == MovementMode.Crawl) && move.Grounded && move.Maneuver == Maneuver.None ? 1f : 0f;
            float crawlEase = 1f - MathF.Exp(-8.5f * dt);
            move.CrawlWeight += (crawlTarget - move.CrawlWeight) * crawlEase;
            if (move.CrawlWeight < 0.001f && crawlTarget == 0f) move.CrawlWeight = 0f;
            if (move.CrawlWeight > 0.999f && crawlTarget == 1f) move.CrawlWeight = 1f;

            // MGSV Prone/Side/Supine ADS Aiming + Shift+Direction Lateral Ground Barrel Roll!
            // - WASD (without Shift) changes front-pointing orientation (move.Yaw) and crawls cleanly!
            // - Shift + ANY direction (W/A/S/D) executes a ground barrel roll across the floor (stopping face-down or face-up based on aim)!
            // - Stationary ADS anchors lower body while upper torso rotates prone -> 50/50 side -> supine (zero head<->feet swap!).
            bool crawlingNow = (move.CrawlHeld || move.Mode == MovementMode.Crawl) && move.Grounded && move.Maneuver == Maneuver.None;
            bool crawlAds = crawlingNow && entity.Has<AimComponent>() && entity.Get<AimComponent>().Aiming;
            bool hasMoveInput = wish.LengthSquared() > 0.04f;
            if (move.CrawlBarrelRolling)
            {
                move.CrawlAiming = false;
                move.CrawlBarrelRollTime += dt;
                float u = Math.Clamp(move.CrawlBarrelRollTime / MathF.Max(0.18f, move.CrawlBarrelRollDuration), 0f, 1f);
                Vector3 bodyRight = Vector3.Normalize(Vector3.Cross(Forward(up, move.Yaw), up));
                Vector3 latVel = bodyRight * (move.CrawlBarrelRollDir * 2.55f * MathF.Sin(u * MathF.PI));
                pos += (latVel * dt).ToDouble();
                hVel = latVel;
                move.CrawlSupineBlend = float.Lerp(move.CrawlBarrelStartSupine, move.CrawlBarrelEndSupine, u);
                if (u >= 1f)
                {
                    move.CrawlBarrelRolling = false;
                    move.CrawlSupine = move.CrawlBarrelEndSupine >= 0.5f;
                    move.CrawlSupineBlend = move.CrawlBarrelEndSupine;
                }
            }
            else if (crawlingNow && crawlAds && crawlShiftHeld && hasMoveInput)
            {
                // MGSV ADS-ONLY Ground Barrel Roll: Shift + ANY direction (W/A/S/D) while AIMING DOWN SIGHTS rolls across the ground!
                Vector3 bodyRight = Vector3.Normalize(Vector3.Cross(Forward(up, move.Yaw), up));
                float wishLat = Vector3.Dot(Vector3.Normalize(wish), bodyRight);
                float rollDir = MathF.Abs(wishLat) > 0.18f ? MathF.Sign(wishLat)
                    : (MathF.Abs(intent.Move.X) > 0.18f ? MathF.Sign(intent.Move.X)
                    : (move.CrawlAimYawRad >= 0f ? -1f : 1f));
                float absAimDeg = MathF.Abs(LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw - move.Yaw)) * (180f / MathF.PI);

                move.CrawlAiming = false;
                move.CrawlBarrelRolling = true;
                move.CrawlBarrelRollTime = 0f;
                move.CrawlBarrelRollDir = rollDir;
                move.CrawlBarrelStartSupine = move.CrawlSupineBlend >= 0.5f ? 1f : 0f;
                // Stops face-up or face-down based on where player is aiming!
                move.CrawlBarrelEndSupine = absAimDeg > 90f ? 1f : 0f;
                move.CrawlBarrelRollDuration = MathF.Abs(move.CrawlBarrelEndSupine - move.CrawlBarrelStartSupine) > 0.5f ? 0.46f : 0.56f;
            }
            else if (crawlingNow && !crawlAds && crawlShiftHeld && hasMoveInput && HasHeadroom(pos, up, 1.05f))
            {
                // MGSV Sprint-to-Stand: Shift + direction while crawling WITHOUT ADS stands straight up to run!
                move.CrawlManual = false;
                move.CrawlAiming = false;
                move.CrawlBarrelRolling = false;
                move.ProneHeadDown = false;
                var rise = move.CrawlSupine ? PostureTransition.SupineToStand : PostureTransition.ProneToStand;
                bool wantBackShift = rise == PostureTransition.ProneToStand && wish.LengthSquared() > 0.04f && Vector3.Dot(wish, forward) < -0.35f;
                move.PostureBackGetUp = wantBackShift;
                move.PostureBackTurnSign = wantBackShift && Vector3.Dot(wish, -right) < 0f ? -1f : 1f;
                float shiftLead = hasLoco && entity.Get<ProceduralLocomotionComponent>().IdleLeadSign < 0f ? -1f : 1f;
                MovementManeuvers.StartPostureTransition(ref move, rise, mirror: shiftLead, endInCrouch: false);
            }
            else if (crawlAds && !hasMoveInput)
            {
                // Stationary ADS in crawl: legs stay anchored while upper body rotates prone (0°) -> 50/50 side (~90°) -> supine (~180°)!
                move.CrawlAiming = true;
                float aimYaw = entity.Get<AimComponent>().Yaw;
                float relAim = LaneMath.WrapAngle(aimYaw - move.Yaw);
                move.CrawlAimYawRad += LaneMath.WrapAngle(relAim - move.CrawlAimYawRad) * (1f - MathF.Exp(-12f * dt));
                float absDeg = MathF.Abs(move.CrawlAimYawRad) * (180f / MathF.PI);
                float tSup = Math.Clamp((absDeg - 40f) / 95f, 0f, 1f);
                tSup = tSup * tSup * (3f - 2f * tSup);
                move.CrawlSupineBlend += (tSup - move.CrawlSupineBlend) * (1f - MathF.Exp(-10f * dt));
                move.CrawlSupine = move.CrawlSupineBlend >= 0.5f;
                hVel *= MathF.Exp(-14f * dt);
            }
            else
            {
                // 50/50 Hemisphere Prone & Supine Crawl Facing:
                // - Front 50% (Dot >= -0.05): HEAD turns smoothly toward travel direction (crawl forward)
                // - Rear 50%  (Dot <  -0.05): LEGS turn smoothly toward travel direction (-wishDir), crawling BACKWARDS
                //   without spinning the entire body 180° to point the head in the direction of travel!
                move.CrawlAiming = false;
                move.CrawlAimYawRad *= MathF.Exp(-9f * dt);
                if (crawlingNow && hasMoveInput)
                {
                    Vector3 curFwd = Forward(up, move.Yaw);
                    Vector3 wishDir = Vector3.Normalize(wish);
                    bool wasRev = hasLoco && entity.Get<ProceduralLocomotionComponent>().Reverse;
                    float dot = Vector3.Dot(wishDir, curFwd);
                    bool rearHemisphere = wasRev ? dot < 0.05f : dot < -0.05f;
                    Vector3 faceDir = rearHemisphere ? -wishDir : wishDir;
                    float wantYaw = YawOf(up, faceDir);
                    float turnRateRad = (postureCfg is { CrawlTurnRateDeg: > 20f } pc ? pc.CrawlTurnRateDeg : 180f) * (MathF.PI / 180f);
                    float dYaw = LaneMath.WrapAngle(wantYaw - move.Yaw);
                    move.Yaw = LaneMath.WrapAngle(move.Yaw + Math.Clamp(dYaw, -turnRateRad * dt, turnRateRad * dt));
                }
                float supineTarget = move.CrawlSupine ? 1f : 0f;
                float supineEase = 1f - MathF.Exp(-6.5f * dt);
                move.CrawlSupineBlend += (supineTarget - move.CrawlSupineBlend) * supineEase;
                if (move.CrawlSupineBlend < 0.001f && supineTarget == 0f) move.CrawlSupineBlend = 0f;
                if (move.CrawlSupineBlend > 0.999f && supineTarget == 1f) move.CrawlSupineBlend = 1f;
            }
        }

        // ------------------------------------------------------------------ write back
        transform.Position = pos;
        // Target override: close to another character the body squares up to them (after whatever turned it above), as
        // long as it is actively fighting: on its feet, free to turn, and doing nothing else. The keys still move it, so it
        // circles and backs off facing them. Not while running past or fleeing (above FaceTargetMaxSpeed), wall running, in
        // the air, rolling, getting up off the floor or reeling from a knockout (and never while down: see IsDisabled).
        move.SquaredUp = move.HasFaceTarget && free && move.Grounded && move.Maneuver == Maneuver.None
            && move.Mode is MovementMode.Free or MovementMode.Lane && !move.GettingUp && move.Woozy < 0.25f
            && hVel.Length() <= move.FaceTargetMaxSpeed;
        bool aimingGun = free && move.Maneuver == Maneuver.None && !move.GettingUp && !move.CrawlHeld && !move.CrawlBarrelRolling &&
            move.Mode is MovementMode.Free or MovementMode.Lane &&
            entity.Has<AimComponent>() && entity.Get<AimComponent>().Aiming &&
            entity.Has<HeldFirearmComponent>() && ActRules.CanAct(entity);
        if (aimingGun)
        {
            // Blade the stance a little, leaving the fine adjustment to the arms.
            float offset = NaturalWeaponsComponent.WieldsLeft(entity) ? -0.14f : 0.14f;
            float delta = LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw + offset - move.Yaw);
            move.Yaw += Math.Clamp(delta, -10f * dt, 10f * dt);
            move.TurningInPlace = false;
        }
        else if (move.SquaredUp)
        {
            Vector3 toTarget = (move.FaceTarget - pos).ToFloat();
            toTarget -= up * Vector3.Dot(toTarget, up);
            if (toTarget.LengthSquared() > 1e-4f && !move.Committed)
            {
                // Clinched (ClinchSystem), the body turns bladed to the opponent rather than square to it.
                float delta = LaneMath.WrapAngle(YawOf(up, toTarget) + move.ClinchYaw - move.Yaw) * MathF.Min(1f, move.FaceTargetTurn * dt);
                move.Yaw += Math.Clamp(delta, -10f * dt, 10f * dt);
                move.TurningInPlace = false;
            }
        }
        else if (intent.FaceLook && move.Maneuver == Maneuver.None && move.Handstand == HandstandPhase.None && entity.Has<AimComponent>())
        {
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw - move.Yaw), -10f * dt, 10f * dt);
            move.TurningInPlace = false;
        }
        if (move.Handstand == HandstandPhase.None && !move.CrawlAiming && !move.CrawlBarrelRolling)
            StepFacingAndTilt(ref move, hVel, up, dt, aimingGun);
        else
            move.Tilt = Vector2.Zero;
        transform.Rotation = Orientation(up, move.Yaw);

        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            bool onWall = move.Mode == MovementMode.WallRun;
            // During WalkDrive, the feet are STILL actively walking/driving until DiveLeap launches off the ground!
            bool feetMoving = (move.Grounded && move.LocoAction == LocomotionAction.None && move.JumpPhase is JumpPhase.None or JumpPhase.Landing
                && (move.Maneuver == Maneuver.None || (move.Maneuver == Maneuver.Roll && move.RollStyle == RollStyle.WalkDrive))) || onWall;
            float groundSpeed = hVel.Length();
            // On a wall the run cycle turns with the speed in the wall plane (along it, up it, or both).
            float runSpeed = onWall ? MathF.Sqrt((hVel - move.WallNormal * Vector3.Dot(hVel, move.WallNormal)).LengthSquared() + vUp * vUp) : groundSpeed;
            loco.MoveSpeed = feetMoving ? runSpeed : 0f;
            loco.PendingTravel += feetMoving ? runSpeed * dt : 0f;
            loco.TravelFed = true;
            // On a wall the feet take the wall gait's long steps: the arm pump turns at the same cadence.
            loco.CycleLengthOverride = onWall ? WallGait.Cycle(runSpeed) : 0f;
            loco.Sneak = Math.Clamp(move.Crouch, 0f, 1f);
            // Backstepping: moving against the facing runs the gait cycle backwards. The flag follows the direction (cosine to
            // the facing, with hysteresis so a strafe never flickers) and changes in the same frame as the move direction does
            // when the velocity passes through zero, so the stride direction the feet use (MoveDirection, flipped when
            // reversing) stays on the facing side and the phase simply starts running the other way: no leg swap. It is kept,
            // not reset, while nearly stopped (the old reset swapped the legs on every stop after a backstep).
            if (groundSpeed > 0.05f)
            {
                loco.MoveDirection = hVel / groundSpeed;
                float cos = Vector3.Dot(hVel / groundSpeed, Forward(up, move.Yaw));
                // Unlocked upright third-person MGSV movement turns & drives forward (never running backwards);
                // aiming, combat-locked stance, FaceLook, OR crawling (prone/supine 50% rear hemisphere) runs the reverse cycle!
                bool canBackpedal = aimingGun || move.InCombat || move.SquaredUp || move.Intent.FaceLook
                    || move.CrawlWeight > 0.35f;
                loco.Reverse = canBackpedal && (loco.Reverse ? cos < 0.05f : cos < -0.05f);
            }
        }

        _rollWasHeld[entity] = move.Intent.Roll;
        _duckWasHeld[entity] = move.Intent.Duck;
        // Edge-triggered intents are consumed.
        move.Intent.Jump = false;
        move.Intent.DuckPressed = false;
        move.Intent.DiveTap = false;
        move.Intent.CrawlToggle = false;
        move.Intent.ProneHideToggle = false;
        move.Intent.HandstandToggle = false;
    }

    /// <summary>
    /// Advances the somersault-to-handstand state machine and 2D inverted-pendulum balance controller.
    /// WASD input gently nudges the inverted pendulum so you can watch hips &amp; legs actively counter-balance over the planted hands!
    /// </summary>
    public static void StepHandstandPhysics(ref CombatMovementComponent move, in MovementIntent intent, float dt, ref Vector3 hVel)
    {
        move.HandstandTime += dt;
        // Stop horizontal travel immediately on handstand so world-pinned hands stay locked directly under the shoulders!
        hVel = Vector3.Zero;

        switch (move.Handstand)
        {
            case HandstandPhase.ArchPlant:
                if (move.HandstandTime >= 0.34f)
                {
                    move.Handstand = HandstandPhase.KickUp;
                    move.HandstandTime = 0f;
                }
                break;

            case HandstandPhase.KickUp:
                if (move.HandstandTime >= 0.58f)
                {
                    move.Handstand = HandstandPhase.Balancing;
                    move.HandstandTime = 0f;
                    // Gentle initial catch velocity that settles cleanly over the hands!
                    move.HandstandTilt = new Vector2(0.015f, 0.03f);
                    move.HandstandTiltVel = new Vector2(-0.04f, 0.08f);
                }
                break;

            case HandstandPhase.Balancing:
                // 2D Inverted Pendulum dynamics: subtle natural balance micro-correction; WASD intentionally disturbs it to test recovery!
                const float gOverL = 9.81f / 1.12f;
                const float kp = 32.0f;
                const float kd = 9.0f;
                float t = move.HandstandTime;
                Vector2 sway = new(
                    0.12f * MathF.Sin(t * 1.9f),
                    0.14f * MathF.Cos(t * 1.6f));
                Vector2 nudge = new(-intent.Move.X * 2.4f, intent.Move.Y * 2.4f);
                Vector2 accel = (gOverL - kp) * move.HandstandTilt - kd * move.HandstandTiltVel + sway + nudge;
                move.HandstandTiltVel += accel * dt;
                move.HandstandTilt += move.HandstandTiltVel * dt;
                move.HandstandTilt = Vector2.Clamp(move.HandstandTilt, new Vector2(-0.22f), new Vector2(0.22f));
                break;

            case HandstandPhase.Exit:
                move.HandstandTilt = Vector2.Lerp(move.HandstandTilt, Vector2.Zero, 1f - MathF.Exp(-12f * dt));
                if (move.HandstandTime >= 0.42f)
                {
                    move.Handstand = HandstandPhase.None;
                    move.HandstandTime = 0f;
                    move.HandstandTilt = Vector2.Zero;
                    move.HandstandTiltVel = Vector2.Zero;
                }
                break;
        }
    }

    private void Initialize(Entity entity, ref CombatMovementComponent move, in TransformComponent transform, Vector3 up)
    {
        Vector3 f = Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        move.Yaw = YawOf(up, f);
        int track = _lanes.NearestTrack(transform.Position);
        if (track >= 0)
        {
            var frame = TrackFrame.From(_lanes.TrackAt(track).Rotation, _lanes.TrackAt(track).Track);
            var rel = (transform.Position - _lanes.TrackAt(track).Origin).ToFloat();
            move.Lane = move.TargetLane = frame.NearestLane(frame.Project(rel).Across);
            move.Facing = Vector3.Dot(f, frame.Along) >= 0f ? 1 : -1;
        }
        move.InFreeZone = track < 0 || _lanes.InZone(transform.Position) || _lanes.UpdateArenaRelease(entity, transform.Position, track);
        move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
        move.Grounded = true;
        move.Initialized = true;
        _hopSpeed[entity] = move.LaneSwitchSpeed;
        _leftLane[entity] = false;
    }

    /// <summary>
    /// Crouching crawls (eased by the crouch spring, so speed follows the body down instead of snapping), blocking walks,
    /// swinging/shooting slows to a shuffle.
    /// </summary>
    private static float ActionSpeedScale(Entity e, ref MovementIntent intent, float crouch)
    {
        float low = Math.Clamp(crouch, 0f, 1f);
        // Brisk MGSV prowling crouch-walk (~1.58 m/s at WalkSpeed 2.2) so live Ctrl+WASD hits full crouch-walk gait;
        // SlowWalk (Alt+Ctrl) still scales down to ~0.98 m/s quiet sneaking!
        float crouchScale = 1f - 0.28f * low;
        if (intent.Duck || low > 0.5f) intent.Run = false;
        if (!e.Has<CombatActionComponent>()) return crouchScale;
        ref var a = ref e.Get<CombatActionComponent>();
        if (a.Ducking || intent.Duck || low > 0.05f) return crouchScale;
        if (a.Blocking) { intent.Run = false; return 0.6f; }
        return a.State switch
        {
            CombatActionState.Windup or CombatActionState.Active => 0.35f,
            CombatActionState.Recovery or CombatActionState.Throwing => 0.6f,
            CombatActionState.Reloading or CombatActionState.Drawing => 0.7f,
            _ => 1f,
        };
    }

    private static bool IsDisabled(Entity e)
    {
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return true;
        if (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().KnockedDown || e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying)) return true;
        if (e.Has<DeadComponent>() || !ActRules.CanAct(e)) return true;
        if (e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().Staggered) return true;
        return false;
    }


    // =========================================================================================================
    // Climbing
    // =========================================================================================================

    public bool TryWall(Vector3D<double> chest, Vector3 dir, Vector3 up, out WorldHit hit, float reach = 0f)
    {
        hit = default;
        if (dir.LengthSquared() < 1e-6f) return false;
        Vector3 d = Vector3.Normalize(dir);
        if (reach <= 0f) reach = BodyRadius + 0.45f;
        return Core.WorldQuery.RaycastWorld(chest, d, reach, out hit) && MathF.Abs(Vector3.Dot(hit.Normal, up)) < 0.7f;
    }

    /// <summary>Computes the character's active posture clearance height (m) for wall &amp; ceiling collision.</summary>
    public static float ComputeClearanceHeight(in CombatMovementComponent move)
    {
        if (move.LocoAction == LocomotionAction.DolphinDive)
            return Asswipe.Shared.Animation.ParametricDiveModel.Evaluate(new Asswipe.Shared.Animation.ParametricDiveInput { Phase = move.LocoActionPhase }).ClearanceHeight;
        if (move.LocoAction == LocomotionAction.CrouchSlide) return 0.78f;
        if (move.PostureTransition != PostureTransition.None)
            return Asswipe.Shared.Animation.ParametricRightingModel.EvaluateClearanceHeight(move.PostureTransition, move.PosturePhase, move.PostureEndInCrouch);
        if (move.Mode == MovementMode.Crawl || move.CrawlHeld) return 0.45f;
        if (move.Maneuver is Maneuver.Roll or Maneuver.AirFlip) return 0.68f;
        if (move.Mode == MovementMode.Scramble) return 0.75f;
        float c = Math.Clamp(move.Crouch, 0f, 1f);
        return 1.65f + (1.05f - 1.65f) * c;
    }

    /// <summary>True when there is at least <paramref name="requiredHeight"/> (m) of vertical clearance above the feet.</summary>
    public bool HasHeadroom(Vector3D<double> pos, Vector3 up, float requiredHeight)
    {
        float start = 0.22f;
        float span = MathF.Max(0.05f, requiredHeight - start);
        return !Core.WorldQuery.RaycastWorld(pos + (up * start).ToDouble(), up, span, out _);
    }

    /// <summary>True when solid walls sit on both left and right within 0.55 m (tight alley / truss corridor -> tuck weapon).</summary>
    private bool IsTightSpace(Vector3D<double> pos, Vector3 up, Vector3 right)
    {
        var chest = pos + (up * MathF.Min(0.95f, 0.65f)).ToDouble();
        return Core.WorldQuery.RaycastWorld(chest, right, 0.55f, out _)
            && Core.WorldQuery.RaycastWorld(chest, -right, 0.55f, out _);
    }

    /// <summary>Removes the part of the velocity that would push the body into a wall (posture-scaled probe heights).</summary>
    private Vector3 CollideWalls(Vector3D<double> pos, Vector3 up, Vector3 hVel, float dt, float clearance, float stepHeight = 0.35f, float clearanceHeight = 1.65f, bool fullDetail = true)
    {
        float speed = hVel.Length();
        if (speed < 1e-4f) return hVel;
        Vector3 dir = hVel / speed;
        Vector3 side = Vector3.Cross(up, dir);
        float radius = MathF.Max(clearanceHeight <= 0.75f ? 0.26f : BodyRadius, clearance);
        ReadOnlySpan<Vector3> probes = [dir, Vector3.Normalize(dir + side), Vector3.Normalize(dir - side)];
        float reach = radius + speed * dt + 0.05f;
        Vector3 half = Vector3.Max(Vector3.Abs(probes[0]), Vector3.Max(Vector3.Abs(probes[1]), Vector3.Abs(probes[2]))) * reach + new Vector3(0.005f);
        float lowProbe = MathF.Max(0.4f, stepHeight + 0.06f);
        // Fast AI path: single forward chest-height ray first! If open air ahead, skip the extra diagonal & knee probes (6x fewer raycasts on open terrain!).
        if (!fullDetail && clearanceHeight > 0.78f)
        {
            var chestOrig = pos + (up * 1.0f).ToDouble();
            if (!Core.WorldQuery.RaycastWorld(chestOrig, dir, reach + 0.15f, out var fwdHit) || MathF.Abs(Vector3.Dot(fwdHit.Normal, up)) > 0.7f)
                return hVel;
            float into0 = Vector3.Dot(hVel, -fwdHit.Normal);
            if (into0 > 0f)
            {
                float gap0 = fwdHit.Distance * MathF.Max(0f, Vector3.Dot(dir, -fwdHit.Normal));
                float allowed0 = MathF.Max(0f, (gap0 - radius) / dt);
                hVel += fwdHit.Normal * MathF.Max(0f, into0 - allowed0);
            }
            return hVel;
        }
        // Single whole-body broadphase reject before checking individual probe heights.
        float midH = (lowProbe + MathF.Min(1.45f, clearanceHeight)) * 0.5f;
        float halfH = MathF.Max(0.25f, (MathF.Min(1.45f, clearanceHeight) - lowProbe) * 0.5f + 0.1f);
        if (!Core.WorldQuery.MayHitStatic(pos + (up * midH).ToDouble(), new Vector3(half.X, halfH, half.Z)))
            return hVel;
        Span<float> heights = stackalloc float[3];
        int count;
        if (clearanceHeight <= 0.50f) { heights[0] = 0.18f; heights[1] = 0.36f; count = 2; }
        else if (clearanceHeight <= 0.78f) { heights[0] = 0.22f; heights[1] = 0.56f; count = 2; }
        else if (!fullDetail) { heights[0] = lowProbe; heights[1] = 1.15f; count = 2; }
        else if (clearanceHeight <= 1.20f) { heights[0] = MathF.Min(lowProbe, 0.38f); heights[1] = 0.72f; heights[2] = 1.00f; count = 3; }
        else { heights[0] = lowProbe; heights[1] = 1.0f; heights[2] = 1.45f; count = 3; }
        for (int hi = 0; hi < count; hi++)
        {
            float h = heights[hi];
            var origin = pos + (up * h).ToDouble();
            if (!Core.WorldQuery.MayHitStatic(origin, half)) continue;
            foreach (var probe in probes)
            {
                if (!Core.WorldQuery.RaycastWorld(origin, probe, reach, out var hit)) continue;
                if (MathF.Abs(Vector3.Dot(hit.Normal, up)) > 0.7f) continue; // a slope/floor, not a wall
                float into = Vector3.Dot(hVel, -hit.Normal);
                if (into <= 0f) continue;
                float gap = hit.Distance * MathF.Max(0f, Vector3.Dot(probe, -hit.Normal)); // distance square to the face
                float allowed = MathF.Max(0f, (gap - radius) / dt);
                hVel += hit.Normal * MathF.Max(0f, into - allowed);
            }
        }
        return hVel;
    }

    /// <summary>Heights of the wall probes above the feet: knees, chest and shoulders.</summary>
    private static readonly float[] WallProbeHeights = { 0.4f, 1.0f, 1.45f };

    /// <summary>Heights for wall depenetration (hips + shoulders).</summary>
    private static readonly float[] DepenetrateHeights = { 0.45f, 1.25f };

    /// <summary>Probe directions for the push-out, round the body (8 directions = 45° spacing).</summary>
    private static readonly Vector3[] RingDirections = Enumerable.Range(0, 8)
        .Select(i => new Vector3(MathF.Sin(i * MathF.PI / 4f), 0f, MathF.Cos(i * MathF.PI / 4f))).ToArray();

    /// <summary>
    /// Pushes the body back out of any wall closer than <paramref name="clearance"/> (rays round the body at the probe
    /// heights; the deepest push per face wins), and takes the velocity into the wall away. Whatever got the body there (a
    /// corner, a sideways slide, a roll, the facing turning the arms into it), it ends every step clear of the wall.
    /// </summary>
    private Vector3D<double> Depenetrate(Vector3D<double> pos, Vector3 up, float clearance, float stepHeight, float clearanceHeight, ref Vector3 hVel, bool fullDetail = true)
    {
        if (clearance <= 0f) return pos;
        float r = clearance + 0.02f;
        float halfH = MathF.Max(0.28f, clearanceHeight * 0.52f);
        // Single whole-body broadphase check before probing individual heights/angles.
        if (!Core.WorldQuery.MayHitStatic(pos + (up * halfH).ToDouble(), new Vector3(r + 0.05f, halfH, r + 0.05f)))
            return pos;
        Quaternion toUp = Upright.Tilt(up);
        int step = fullDetail ? 1 : 2; // 8 directions for player/blocked, 4 cardinal directions for open-field AI sweep
        Span<Vector3> probes = stackalloc Vector3[RingDirections.Length];
        Vector3 half = Vector3.Zero;
        for (int i = 0; i < probes.Length; i += step)
        {
            probes[i] = Vector3.Transform(RingDirections[i], toUp);
            half = Vector3.Max(half, Vector3.Abs(probes[i]));
        }
        half = half * r + new Vector3(0.005f);
        Span<float> heights = stackalloc float[2];
        int hCount;
        if (!fullDetail || clearanceHeight <= 0.75f)
        {
            heights[0] = clearanceHeight <= 0.75f ? MathF.Min(0.32f, clearanceHeight * 0.55f) : 0.95f;
            hCount = 1;
        }
        else
        {
            heights[0] = MathF.Max(0.45f, stepHeight + 0.08f);
            heights[1] = MathF.Min(1.25f, clearanceHeight * 0.80f);
            hCount = 2;
        }
        int maxPasses = fullDetail ? 2 : 1;
        for (int pass = 0; pass < maxPasses; pass++)
        {
            Vector3 push = Vector3.Zero;
            for (int hi = 0; hi < hCount; hi++)
            {
                float h = heights[hi];
                var origin = pos + (up * h).ToDouble();
                if (fullDetail && !Core.WorldQuery.MayHitStatic(origin, half)) continue;
                for (int pi = 0; pi < probes.Length; pi += step)
                {
                    var probe = probes[pi];
                    if (!Core.WorldQuery.RaycastWorld(origin, probe, r, out var hit)) continue;
                    // Embedded-in-convex escape: if a ray started inside a rock/trunk collider (hit.Distance == 0),
                    // cast inward from 1.6 m outside along -probe to find the true outward surface & eject cleanly!
                    if (hit.Distance <= 1e-4f)
                    {
                        const float escapeReach = 1.6f;
                        var outer = origin + (probe * escapeReach).ToDouble();
                        if (Core.WorldQuery.RaycastWorld(outer, -probe, escapeReach, out var backHit) && backHit.Distance > 1e-3f)
                        {
                            if (MathF.Abs(Vector3.Dot(backHit.Normal, up)) <= 0.75f)
                            {
                                Vector3 bn = backHit.Normal - up * Vector3.Dot(backHit.Normal, up);
                                if (bn.LengthSquared() > 1e-6f)
                                {
                                    bn = Vector3.Normalize(bn);
                                    float depth = (escapeReach - backHit.Distance) + clearance;
                                    float needEsc = depth - Vector3.Dot(push, bn);
                                    if (needEsc > 0f) push += bn * needEsc;
                                }
                            }
                        }
                        continue;
                    }
                    if (MathF.Abs(Vector3.Dot(hit.Normal, up)) > 0.7f) continue;
                    Vector3 n = hit.Normal - up * Vector3.Dot(hit.Normal, up);
                    if (n.LengthSquared() < 1e-6f) continue;
                    n = Vector3.Normalize(n);
                    float gap = hit.Distance * Vector3.Dot(probe, -n);
                    if (gap <= 0f || gap >= clearance) continue;
                    float need = clearance - gap - Vector3.Dot(push, n); // what the push so far has not covered
                    if (need > 0f) push += n * need;
                }
            }
            if (push.LengthSquared() < 1e-8f) break;
            pos += push.ToDouble();
            Vector3 pn = Vector3.Normalize(push);
            float into = Vector3.Dot(hVel, -pn);
            if (into > 0f) hVel += pn * into;
        }
        return pos;
    }

    // =========================================================================================================
    // Frames
    // =========================================================================================================

    /// <summary>Which way is up for a character: its own up, or how it stands before it has moved. +Y for a ghost, which has no feet.</summary>
    public static Vector3 UpOf(Entity e) => e.Has<BodyUpComponent>() && e.Get<BodyUpComponent>().Up is var up && up.LengthSquared() > 0.5f ? up
        : e.Has<CombatMovementComponent>() ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, e.Get<TransformComponent>().Rotation)) : Vector3.UnitY;

    /// <summary>The point this far (m) over an entity's feet, whichever way is up for it.</summary>
    public static Vector3D<double> Above(Entity e, float height) => e.Get<TransformComponent>().Position + (UpOf(e) * height).ToDouble();

    /// <summary>Rotation taking +Y to <paramref name="up"/>, then yawing about it.</summary>
    public static Quaternion Orientation(Vector3 up, float yaw)
    {
        Quaternion align = Upright.Tilt(up);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), align));
    }

    public static Vector3 Forward(Vector3 up, float yaw) => Vector3.Transform(Vector3.UnitZ, Orientation(up, yaw));

    /// <summary>Yaw (about <paramref name="up"/>) whose forward is <paramref name="direction"/> projected on the ground plane.</summary>
    public static float YawOf(Vector3 up, Vector3 direction)
    {
        Quaternion inv = Quaternion.Inverse(Upright.Tilt(up));
        Vector3 local = Vector3.Transform(direction, inv);
        if (local.X * local.X + local.Z * local.Z < 1e-8f) return 0f;
        return MathF.Atan2(local.X, local.Z);
    }

    /// <summary>
    /// Free roam with <see cref="CombatMovementComponent.FollowLook"/>: swing the body toward the aim yaw while driving or
    /// turning, and when standing, start an on-the-spot turn once the look is past the threshold and keep turning until the
    /// body has caught up.
    /// </summary>
    private static void FollowLookFree(Entity entity, ref CombatMovementComponent move, in MovementIntent intent, Vector3 up, float dt)
    {
        if (!move.FollowLook || !entity.Has<AimComponent>() || move.Maneuver != Maneuver.None) { move.TurningInPlace = false; return; }
        const float deg = MathF.PI / 180f;
        float delta = LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw - move.Yaw);
        bool moving = MathF.Abs(intent.Move.Y) > 0.1f || MathF.Abs(intent.Move.X) > 0.1f || !move.Grounded;
        if (move.HoldFacing || move.SquaredUp) { move.TurningInPlace = false; return; } // off a wall: the facing holds until landing; near a target it faces them
        if (moving)
        {
            move.TurningInPlace = false;
            move.Yaw += Math.Clamp(delta, -move.LookFollowRate * deg * dt, move.LookFollowRate * deg * dt);
            return;
        }
        if (!move.TurningInPlace && MathF.Abs(delta) > move.TurnInPlaceThreshold * deg) move.TurningInPlace = true;
        if (!move.TurningInPlace) return;
        move.Yaw += Math.Clamp(delta, -move.TurnInPlaceRate * deg * dt, move.TurnInPlaceRate * deg * dt);
        if (MathF.Abs(LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw - move.Yaw)) < 3f * deg) move.TurningInPlace = false;
    }

    /// <summary>
    /// Unit ground-plane direction the movement keys push this frame (zero with none held). Overgrowth movement
    /// (<see cref="CombatMovementComponent.VelocityFacing"/>) and the over-the-shoulder camera read them relative to the camera
    /// (the aim yaw); tank controls relative to the body; side-view lanes along the track.
    /// </summary>
    private static Vector3 WishDirection(Entity entity, in CombatMovementComponent move, in MovementIntent intent, Vector3 up,
        Vector3 forward, Vector3 right, bool free, in TrackFrame frame)
    {
        Vector2 m = intent.Move;
        if (m.LengthSquared() < 0.01f) return Vector3.Zero;
        Vector3 wish;
        if (move.VelocityFacing || (free && move.CameraRelativeMove))
        {
            Vector3 camFwd = forward;
            if (entity.Has<AimComponent>() && entity.Get<AimComponent>().Initialized) camFwd = Forward(up, entity.Get<AimComponent>().Yaw);
            Vector3 camRight = Vector3.Normalize(Vector3.Cross(camFwd, up));
            wish = camFwd * m.Y + camRight * m.X;
        }
        else if (free) wish = forward * m.Y + right * m.X;
        else wish = frame.Along * m.X;
        return wish.LengthSquared() > 1e-6f ? Vector3.Normalize(wish) : Vector3.Zero;
    }

    /// <summary>The move intent (as the keys give it) that pushes a free-moving character a way along the ground: the reverse of <see cref="WishDirection"/>.</summary>
    public static Vector2 IntentToward(Entity entity, in CombatMovementComponent move, Vector3 way)
    {
        Vector3 up = UpOf(entity);
        way -= up * Vector3.Dot(way, up);
        if (way.LengthSquared() < 1e-8f) return Vector2.Zero;
        bool byCamera = (move.VelocityFacing || move.CameraRelativeMove) && entity.Has<AimComponent>() && entity.Get<AimComponent>().Initialized;
        Vector3 forward = Forward(up, byCamera ? entity.Get<AimComponent>().Yaw : move.Yaw);
        return Vector2.Normalize(new Vector2(Vector3.Dot(way, Vector3.Cross(forward, up)), Vector3.Dot(way, forward)));
    }

    /// <summary>
    /// MGSV-style velocity-driven ground controller: immediate frame-1 intent acceleration (zero Overgrowth lean-gated lag),
    /// cancelable plant-and-cut 180° pivots, hard sprint braking slides, sprint-to-crouch slides, and Dolphin Dive -> Prone
    /// (with hold-to-upgrade into Parkour Dive-Roll).
    /// </summary>
    public static void StepMgsvGroundMove(
        ref CombatMovementComponent move,
        in MovementIntent intent,
        Vector3 wish,
        Vector3 up,
        Vector3 forward,
        Vector3 right,
        float speed,
        float dt,
        bool aiming,
        float gaitPhase,
        ref Vector3 hVel,
        Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent? config = null)
    {
        var cfg = config ?? Asswipe.Shared.Components.Animation.ProceduralMotionConfigComponent.Default;
        move.TurningInPlace = false;
        if (move.PivotCooldown > 0f) move.PivotCooldown = MathF.Max(0f, move.PivotCooldown - dt);

        // Grounded crawl & whole-body righting transitions use smooth drag traction with zero braking slides.
        if (move.Mode == MovementMode.Crawl || move.PostureTransition != PostureTransition.None)
        {
            move.LocoAction = LocomotionAction.None;
            float magC = Math.Clamp(intent.Move.Length(), 0f, 1f);
            Vector3 targetC = wish * (magC * speed);
            float crawlRate = targetC.LengthSquared() < hVel.LengthSquared() ? 8.5f : 5.5f;
            hVel = LaneMath.MoveTowards(hVel, targetC, crawlRate * dt);
            move.GroundPush = targetC.LengthSquared() > 1e-4f ? (targetC - hVel) / MathF.Max(dt, 1e-3f) : Vector3.Zero;
            move.HasGroundPush = targetC.LengthSquared() > 1e-4f;
            if (targetC == Vector3.Zero && hVel.LengthSquared() < 0.0025f) hVel = Vector3.Zero;
            return;
        }

        // --- 1. Step active MGSV LocomotionAction (DolphinDive, Pivot180, BrakeStop, CrouchSlide, FootPivot) ---
        bool canceledAction = false;
        if (move.LocoAction != LocomotionAction.None)
        {
            move.LocoActionTime += dt;
            float phase = move.LocoActionPhase;
            float brakeFric = MathF.Max(4f, cfg.BrakeSlideFriction);

            switch (move.LocoAction)
            {
                case LocomotionAction.DolphinDive:
                {
                    if (intent.Roll) move.DiveHoldTime += dt;
                    // Holding C past 0.14s during initial dive lunge seamlessly upgrades into Stage 2 Parkour Dive-Roll!
                    if (intent.Roll && move.DiveHoldTime >= 0.14f && phase < 0.40f)
                    {
                        move.LocoAction = LocomotionAction.None;
                        MovementManeuvers.StartRoll(ref move, move.LocoActionDir, MathF.Max(hVel.Length(), move.RollMinSpeed + 0.5f), forward, right, fromCrouch: false);
                        move.RollStyle = RollStyle.DiveLeap;
                        move.RollSubPhase = 0.36f; // Already pushed off during dive launch -> straight into ballistic flight & hand-catch!
                        move.RollLaunchPending = false;
                        return;
                    }

                    // Horizontal flight (0..0.48), then chest/forearm prone slide decelerating cleanly into prone!
                    float spdNow = hVel.Length();
                    if (phase >= 0.48f && spdNow > 1e-4f)
                    {
                        float decel = brakeFric * 0.80f;
                        float nextSpd = MathF.Max(0f, spdNow - decel * dt);
                        hVel = (hVel / spdNow) * nextSpd;
                    }

                    // MGSV:TPP Late-Slide Sprint/Crouch Bolt (slide_zoom F49->F59!):
                    // pressing Jump or Sprint+Forward during the late slide (>= 0.72) chains STRAIGHT into an explosive
                    // forward get-up into crouch-run/sprint without pausing dead on the ground!
                    if (phase >= 0.72f && !aiming && (intent.Jump || (intent.Run && wish.LengthSquared() > 0.04f)))
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        move.CrawlHeld = false;
                        move.CrawlManual = false;
                        move.CrawlSupine = false;
                        move.CrawlWeight = 0f;
                        move.PostureBackGetUp = wish.LengthSquared() > 0.04f && Vector3.Dot(wish, forward) < -0.35f;
                        move.PostureBackTurnSign = move.PostureBackGetUp && Vector3.Dot(wish, -right) < 0f ? -1f : 1f;
                        MovementManeuvers.StartPostureTransition(ref move, PostureTransition.ProneToStand, mirror: 1f, endInCrouch: intent.Duck);
                        // Hands are ALREADY planted under shoulders at end of dive slide -> skip early elbow-press into runner's-blocks drive!
                        move.PosturePhase = 0.28f;
                        return;
                    }

                    // MGSV:TPP Aim Cancel immediately after touchdown (>= 0.48) or natural completion settles directly into Prone Crawl!
                    if (phase >= 1f || (aiming && phase >= 0.48f))
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        move.Mode = MovementMode.Crawl;
                        move.CrawlHeld = true;
                        move.CrawlManual = true;
                        move.CrawlSupine = false;
                        move.CrawlWeight = 1f;
                        move.CrawlSupineBlend = 0f;
                    }
                    return;
                }

                case LocomotionAction.BrakeStop:
                {
                    // MGSV zero-clunk cancel: any movement input, Jump, or Aim exits the braking slide on frame 1!
                    if (wish.LengthSquared() > 0.04f || intent.Jump || aiming)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        canceledAction = true;
                        break;
                    }
                    float spdNow = hVel.Length();
                    float nextSpd = MathF.Max(0f, spdNow - brakeFric * dt);
                    hVel = spdNow > 1e-4f ? (hVel / spdNow) * nextSpd : Vector3.Zero;
                    if (phase >= 1f || nextSpd < 0.08f)
                    {
                        hVel = Vector3.Zero;
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                    }
                    return;
                }

                case LocomotionAction.Pivot180:
                {
                    // Cancelable by Jump or Aim immediately; live wish updates target launch direction smoothly!
                    if (intent.Jump || aiming)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        break;
                    }
                    if (wish.LengthSquared() > 0.04f)
                    {
                        // Detect circular WASD mashing mid-pivot (wish continuing to rotate in the same turn direction):
                        // seamlessly hand off to continuous MGSV centrifugal lean-turning instead of braking!
                        float origDirSign = MathF.Sign(move.LocoPivotAngleRad);
                        float wishDeltaFromTarget = LaneMath.WrapAngle(YawOf(up, wish) - YawOf(up, move.LocoPivotTargetDir));
                        if (origDirSign != 0f && wishDeltaFromTarget * origDirSign > 35f * (MathF.PI / 180f) && hVel.Length() > 1.8f)
                        {
                            move.LocoAction = LocomotionAction.None;
                            move.LocoActionTime = 0f;
                            move.PivotCooldown = 0.60f;
                            move.SustainedTurnTime = 0.55f;
                            move.LeanTurnIntensity = MathF.Max(move.LeanTurnIntensity, 0.55f);
                            move.LeanTurnSign = origDirSign;
                            canceledAction = true;
                            break;
                        }
                        move.LocoPivotTargetDir = Vector3.Normalize(Vector3.Lerp(move.LocoPivotTargetDir, wish, 1f - MathF.Exp(-14f * dt)));
                    }

                    const float pivotSplit = 0.56f;
                    if (phase < pivotSplit)
                    {
                        // Phase A: Lead leg shoots out ahead sliding to bleed incoming momentum!
                        float spdNow = hVel.Length();
                        float nextSpd = MathF.Max(0f, spdNow - brakeFric * 1.18f * dt);
                        hVel = spdNow > 1e-4f ? (hVel / spdNow) * nextSpd : Vector3.Zero;
                    }
                    else
                    {
                        // Phase B: Planted pivot foot locks to ground while body whips 180° & launches in opposite direction!
                        Vector3 launchDir = move.LocoPivotTargetDir.LengthSquared() > 0.04f ? Vector3.Normalize(move.LocoPivotTargetDir) : -move.LocoActionDir;
                        float targetSpd = MathF.Max(speed, move.WalkSpeed * 1.15f);
                        float launchAccel = MathF.Max(10f, cfg.MgsvAccel) * 1.35f;
                        hVel = LaneMath.MoveTowards(hVel, launchDir * targetSpd, launchAccel * dt);
                        float delta = LaneMath.WrapAngle(YawOf(up, launchDir) - move.Yaw);
                        move.Yaw += Math.Clamp(delta, -18f * dt, 18f * dt);
                    }

                    if (phase >= 1f)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        move.PivotCooldown = 0.45f;
                    }
                    return;
                }

                case LocomotionAction.CrouchSlide:
                {
                    if (intent.Jump || aiming)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        break;
                    }
                    float spdNow = hVel.Length();
                    float floorSpd = intent.Move.LengthSquared() > 0.04f ? MathF.Max(speed, 1.5f) : 0f;
                    float nextSpd = MathF.Max(floorSpd, spdNow - 10.5f * dt);
                    hVel = spdNow > 1e-4f ? (hVel / spdNow) * nextSpd : Vector3.Zero;
                    if (phase >= 1f || spdNow <= floorSpd + 0.05f)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                    }
                    return;
                }

                case LocomotionAction.FootPivot:
                {
                    // Zero animation lock: Jump or Aim cancels immediately; live wish steers exit direction!
                    if (intent.Jump || aiming)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        move.PivotCooldown = 0.35f;
                        canceledAction = true;
                        break;
                    }
                    if (wish.LengthSquared() > 0.04f)
                    {
                        // Detect circular WASD mashing mid-pivot (wish continuing to rotate in the same turn direction):
                        // seamlessly hand off to continuous MGSV centrifugal lean-turning instead of braking!
                        float origDirSign = MathF.Sign(move.LocoPivotAngleRad);
                        float wishDeltaFromTarget = LaneMath.WrapAngle(YawOf(up, wish) - YawOf(up, move.LocoPivotTargetDir));
                        if (origDirSign != 0f && wishDeltaFromTarget * origDirSign > 35f * (MathF.PI / 180f) && hVel.Length() > 1.8f)
                        {
                            move.LocoAction = LocomotionAction.None;
                            move.LocoActionTime = 0f;
                            move.PivotCooldown = 0.60f;
                            move.SustainedTurnTime = 0.55f;
                            move.LeanTurnIntensity = MathF.Max(move.LeanTurnIntensity, 0.55f);
                            move.LeanTurnSign = origDirSign;
                            canceledAction = true;
                            break;
                        }
                        move.LocoPivotTargetDir = Vector3.Normalize(Vector3.Lerp(move.LocoPivotTargetDir, wish, 1f - MathF.Exp(-14f * dt)));
                    }

                    const float deg = MathF.PI / 180f;
                    const float pivotSplit = 0.44f;
                    Vector3 targetDir = move.LocoPivotTargetDir.LengthSquared() > 0.04f ? Vector3.Normalize(move.LocoPivotTargetDir) : forward;
                    float yawErrP = LaneMath.WrapAngle(YawOf(up, targetDir) - move.Yaw);
                    float absErrP = MathF.Abs(yawErrP);
                    // Front-loaded TPP snap rotation while body pivots around the ground-locked foot!
                    float snapRate = MathF.Max(6f, cfg.HardTurnSnapRate);
                    float expStep = absErrP * (1f - MathF.Exp(-snapRate * dt));
                    float stepMag = MathF.Min(absErrP, MathF.Max(expStep, 600f * deg * dt));
                    move.Yaw = LaneMath.WrapAngle(move.Yaw + MathF.Sign(yawErrP) * stepMag);
                    move.LeanTurnIntensity *= MathF.Exp(-MathF.Max(1.5f, cfg.LeanTurnBleedRate) * dt);

                    Vector3 beforeP = hVel;
                    Vector3 newFwdP = Forward(up, move.Yaw);
                    float magP = Math.Clamp(intent.Move.Length(), 0f, 1f);
                    if (phase < pivotSplit)
                    {
                        // Phase A: Planted pivot foot generates crisp ground-reaction braking impulse to arrest incoming
                        // opposing momentum immediately (zero backwards sliding!), while preserving positive carry on 65°-115° cuts!
                        float carryAlong = MathF.Max(0f, Vector3.Dot(hVel, targetDir));
                        float alignP = Math.Clamp(Vector3.Dot(newFwdP, targetDir), 0f, 1f);
                        float plantCarry = MathF.Max(carryAlong * 0.85f, magP * speed * alignP * 0.65f);
                        Vector3 plantTarget = newFwdP * plantCarry;
                        bool opposing = Vector3.Dot(hVel, newFwdP) < 0f || Vector3.Dot(hVel, targetDir) < 0f;
                        float absorbRate = MathF.Min(MathF.Max(cfg.MgsvDecel, brakeFric) * (opposing ? 2.0f : 1.15f), GripLimit(move));
                        hVel = LaneMath.MoveTowards(hVel, plantTarget, absorbRate * dt);
                    }
                    else
                    {
                        // Phase B: Triple-extension push-off straight along the new heading from the locked pivot foot!
                        float exitSpd = wish.LengthSquared() > 0.04f ? MathF.Max(magP * speed, MathF.Min(speed, move.WalkSpeed * 1.05f)) : 0f;
                        Vector3 launchTarget = targetDir * exitSpd;
                        float launchAccel = MathF.Min(MathF.Max(10f, cfg.MgsvAccel) * 1.35f, GripLimit(move));
                        hVel = LaneMath.MoveTowards(hVel, launchTarget, launchAccel * dt);
                        if (wish.LengthSquared() <= 0.04f && phase >= 0.72f)
                        {
                            move.LocoAction = LocomotionAction.None;
                            move.LocoActionTime = 0f;
                            move.PivotCooldown = 0.45f;
                            return;
                        }
                    }

                    move.GroundPush = dt > 1e-5f ? (hVel - beforeP) / dt : Vector3.Zero;
                    move.HasGroundPush = move.GroundPush.LengthSquared() > 1e-4f;
                    if (phase >= 1f)
                    {
                        move.LocoAction = LocomotionAction.None;
                        move.LocoActionTime = 0f;
                        move.PivotCooldown = 0.45f;
                    }
                    return;
                }
            }
        }

        // --- 2. Check MGSV Braking Slide, 180° Plant-and-Cut & Whole-Body Foot Pivot Triggers ---
        float curSpd = hVel.Length();
        float minSlideSpd = MathF.Max(1.8f, cfg.BrakeSlideMinSpeed);
        bool circling = move.PivotCooldown > 0f || move.LeanTurnIntensity > 0.22f || move.SustainedTurnTime > 0.20f;
        if (!canceledAction && !circling && move.Grounded && !move.InCombat && !move.SquaredUp && !aiming && !intent.FaceLook)
        {
            const float deg = MathF.PI / 180f;
            if (curSpd >= minSlideSpd)
            {
                Vector3 velDir = hVel / curSpd;
                if (wish.LengthSquared() > 0.04f)
                {
                    float cosRev = MathF.Cos(Math.Clamp(cfg.PivotReversalDeg, 90f, 170f) * deg);
                    float dotVelWish = Vector3.Dot(velDir, wish);
                    if (dotVelWish <= cosRev)
                    {
                        // Hard >=115° direction reversal at sprint -> MGSV 180° Plant-and-Cut Pivot!
                        float revErr = LaneMath.WrapAngle(YawOf(up, wish) - move.Yaw);
                        move.LocoAction = LocomotionAction.Pivot180;
                        move.LocoActionTime = 0f;
                        move.LocoActionDuration = Math.Clamp(0.28f + (curSpd - minSlideSpd) * 0.045f, 0.28f, 0.44f);
                        move.LocoActionSpeed = curSpd;
                        move.LocoActionDir = velDir;
                        move.LocoPivotTargetDir = wish;
                        move.LocoPivotAngleRad = revErr;
                        move.LocoActionMirror = gaitPhase < 0.5f ? 1f : -1f;
                        return;
                    }
                    // Sharp 80°..115° athletic sidestep cut from committed sprint -> plant OUTSIDE foot & pivot!
                    if (dotVelWish <= MathF.Cos(80f * deg))
                    {
                        float cutErr = LaneMath.WrapAngle(YawOf(up, wish) - move.Yaw);
                        move.LocoAction = LocomotionAction.FootPivot;
                        move.LocoActionTime = 0f;
                        move.LocoActionDuration = Math.Clamp(0.23f + (curSpd - 1.5f) * 0.020f + MathF.Abs(cutErr) * 0.025f, 0.23f, 0.33f);
                        move.LocoActionSpeed = curSpd;
                        move.LocoActionDir = velDir;
                        move.LocoPivotTargetDir = wish;
                        move.LocoPivotAngleRad = cutErr;
                        // Biomechanical pivot foot rule: default OUTWARD foot (physics braces outside CoM);
                        // use INWARD foot ONLY when CoM is already banked way inward at high speed!
                        bool deepInward = curSpd >= 2.8f && move.LeanTurnIntensity > 0.50f && (move.LeanTurnSign * cutErr > 0f);
                        move.LocoActionMirror = deepInward
                            ? (cutErr >= 0f ? 1f : -1f)
                            : (cutErr >= 0f ? -1f : 1f);
                        return;
                    }
                }
                else if (curSpd >= minSlideSpd + 1.0f)
                {
                    // Releasing input from full sprint -> MGSV Lead-Leg Plant-Stop Braking Slide!
                    move.LocoAction = LocomotionAction.BrakeStop;
                    move.LocoActionTime = 0f;
                    move.LocoActionDuration = Math.Clamp(0.26f + (curSpd - minSlideSpd) * 0.04f, 0.26f, 0.40f);
                    move.LocoActionSpeed = curSpd;
                    move.LocoActionDir = velDir;
                    move.LocoActionMirror = gaitPhase < 0.5f ? 1f : -1f;
                    return;
                }
            }
            else if (wish.LengthSquared() > 0.04f)
            {
                float yawErr0 = LaneMath.WrapAngle(YawOf(up, wish) - move.Yaw);
                float absErr0 = MathF.Abs(yawErr0);
                // Genuine sudden cut (>=80° at >=2.0 m/s) OR near-idle hard reversal (>=115° at <1.2 m/s) -> FootPivot!
                // Circular WASD mashing stays in smooth MGSV lean-turning instead of repeatedly braking!
                bool midCut = curSpd >= 2.0f && absErr0 >= 80f * deg;
                bool standReversal = curSpd < 1.2f && absErr0 >= 115f * deg;
                if (midCut || standReversal)
                {
                    move.LocoAction = LocomotionAction.FootPivot;
                    move.LocoActionTime = 0f;
                    move.LocoActionDuration = Math.Clamp(0.21f + curSpd * 0.022f + (absErr0 / MathF.PI) * 0.04f, 0.21f, 0.30f);
                    move.LocoActionSpeed = curSpd;
                    move.LocoActionDir = curSpd > 0.1f ? hVel / curSpd : forward;
                    move.LocoPivotTargetDir = wish;
                    move.LocoPivotAngleRad = yawErr0;
                    // Default OUTWARD foot for normal cuts; INWARD foot ONLY when going very slowly (<1.2 m/s) or deeply banked inward at speed!
                    bool deepInward0 = curSpd >= 2.8f && move.LeanTurnIntensity > 0.50f && (move.LeanTurnSign * yawErr0 > 0f);
                    bool useInward0 = curSpd < 1.2f || deepInward0;
                    move.LocoActionMirror = useInward0
                        ? (yawErr0 >= 0f ? 1f : -1f)
                        : (yawErr0 >= 0f ? -1f : 1f);
                    return;
                }
            }
        }

        // --- 3. MGSV:TPP Front-Loaded Hard Turns, Centrifugal Lean Turning & Forward-Coupled Traction ---
        float mag = Math.Clamp(intent.Move.Length(), 0f, 1f);
        float bleedRate = MathF.Max(1.5f, cfg.LeanTurnBleedRate);
        if (!move.Grounded || move.InCombat || move.SquaredUp || aiming || intent.FaceLook)
        {
            move.LeanTurnIntensity = MathF.Max(0f, move.LeanTurnIntensity - bleedRate * dt);
            Vector3 lockedTarget = wish * (mag * speed);
            if (!move.Grounded || move.InCombat || move.SquaredUp)
            {
                hVel = LaneMath.MoveTowards(hVel, lockedTarget, Rate(move, curSpd, lockedTarget.Length()) * dt);
                return;
            }
            bool lockedBraking = lockedTarget.LengthSquared() < hVel.LengthSquared() - 1e-3f;
            float lockedAccel = MathF.Min(lockedBraking ? MathF.Max(6f, cfg.MgsvDecel) : MathF.Max(6f, cfg.MgsvAccel), GripLimit(move));
            Vector3 lockedBefore = hVel;
            hVel = LaneMath.MoveTowards(hVel, lockedTarget, lockedAccel * dt);
            move.GroundPush = dt > 1e-5f ? (hVel - lockedBefore) / dt : Vector3.Zero;
            move.HasGroundPush = move.GroundPush.LengthSquared() > 1e-4f;
            if (lockedTarget == Vector3.Zero && hVel.LengthSquared() < 0.0025f) hVel = Vector3.Zero;
            return;
        }

        Vector3 before = hVel;
        if (wish.LengthSquared() > 0.04f && mag > 0.05f)
        {
            const float deg = MathF.PI / 180f;
            float wishYaw = YawOf(up, wish);
            float yawErr = LaneMath.WrapAngle(wishYaw - move.Yaw);
            float absErr = MathF.Abs(yawErr);

            // Track continuous circular turning so mashing WASD in a circle stays in smooth lean-turning instead of stutter-braking!
            if (absErr > 22f * deg && curSpd > 0.8f)
            {
                float turnDir = MathF.Sign(yawErr);
                if (MathF.Abs(move.LeanTurnSign) < 0.2f || turnDir * move.LeanTurnSign > 0f)
                    move.SustainedTurnTime = MathF.Min(1.5f, move.SustainedTurnTime + dt);
                else
                    move.SustainedTurnTime = MathF.Max(0f, move.SustainedTurnTime - dt * 2.5f);
            }
            else
            {
                move.SustainedTurnTime = MathF.Max(0f, move.SustainedTurnTime - dt * 2.2f);
            }

            // Hard Turn from near-rest (curSpd < 1.35 m/s, >105°): MGSV:TPP Front-Loaded Turn scaled by stance (much slower in Crouch!).
            // At moving speed (e.g. mashing WASD in a circle while on pivot cooldown), carve smoothly via lean-turning instead of braking!
            if (absErr > 105f * deg && curSpd < 1.35f)
            {
                float crouch01 = Math.Clamp(move.Crouch, 0f, 1f);
                float snapRate = MathF.Max(4f, cfg.HardTurnSnapRate) * float.Lerp(1.0f, 0.42f, crouch01);
                float expStep = absErr * (1f - MathF.Exp(-snapRate * dt));
                float maxSnapDeg = float.Lerp(380f, 200f, crouch01);
                float minSnapDeg = float.Lerp(310f, 165f, crouch01);
                float stepMag = MathF.Min(absErr, Math.Clamp(expStep, minSnapDeg * deg * dt, maxSnapDeg * deg * dt));
                move.Yaw = LaneMath.WrapAngle(move.Yaw + MathF.Sign(yawErr) * stepMag);
                move.LeanTurnIntensity *= MathF.Exp(-bleedRate * 1.5f * dt);

                Vector3 newFwd = Forward(up, move.Yaw);
                float align = Math.Clamp(Vector3.Dot(newFwd, wish), 0f, 1f);
                // Bleed any residual momentum along old heading and accelerate forward only as facing comes around!
                Vector3 pivotTarget = newFwd * (mag * speed * align);
                float pivotAccel = MathF.Min(MathF.Max(cfg.MgsvDecel, cfg.BrakeSlideFriction) * 1.1f, GripLimit(move));
                hVel = LaneMath.MoveTowards(hVel, pivotTarget, pivotAccel * dt);
            }
            else
            {
                // Soft / Medium / Circular Turn: stance- & gait-differentiated turn rate (Crouch < Sprint < Walk < Jog)!
                float baseRateDeg = ComputeStanceGaitTurnRateDeg(in move, curSpd, speed);
                float crouch01 = Math.Clamp(move.Crouch, 0f, 1f);
                float tightBoostDeg = absErr > 75f * deg
                    ? float.Lerp(0f, float.Lerp(55f, 22f, crouch01), Math.Clamp((absErr - 75f * deg) / (90f * deg), 0f, 1f))
                    : 0f;
                float maxTurn = MathF.Min(move.FacingTurnRate * deg, (baseRateDeg + tightBoostDeg) * deg) * dt;
                float yawStep = Math.Clamp(yawErr, -maxTurn, maxTurn);
                move.Yaw = LaneMath.WrapAngle(move.Yaw + yawStep);

                // Centrifugal Lean Turning (MGSV:TPP tight activation radius, speed drop on tight circles, snappy bleed-off when straightening)
                float liveYawRate = dt > 1e-4f ? MathF.Abs(yawStep / dt) : 0f;
                float minCurv = MathF.Max(0.4f, cfg.LeanTurnMinCurvature);
                float wantLean = (liveYawRate > minCurv && curSpd > 1.35f)
                    ? Math.Clamp((liveYawRate - minCurv) / 3.8f, 0f, 1f) * Math.Clamp((curSpd - 1.2f) / 2.2f, 0f, 1f)
                    : 0f;
                if (wantLean > move.LeanTurnIntensity)
                    move.LeanTurnIntensity += (wantLean - move.LeanTurnIntensity) * (1f - MathF.Exp(-10f * dt));
                else
                    move.LeanTurnIntensity += (wantLean - move.LeanTurnIntensity) * (1f - MathF.Exp(-bleedRate * dt));

                if (liveYawRate > 0.35f)
                {
                    float targetSign = MathF.Sign(yawStep);
                    move.LeanTurnSign += (targetSign - move.LeanTurnSign) * (1f - MathF.Exp(-14f * dt));
                }

                float leanSpeedMult = 1f - Math.Clamp(cfg.LeanTurnSpeedDrop, 0f, 0.55f) * move.LeanTurnIntensity;
                Vector3 newFwd = Forward(up, move.Yaw);
                float wishBlend = absErr < 0.75f ? 0.22f * (1f - absErr / 0.75f) : 0f;
                Vector3 driveDir = Vector3.Normalize(newFwd * (1f - wishBlend) + wish * wishBlend);
                // Don't double-penalize speed on top of leanSpeedMult: circular lean turning already drops speed cleanly!
                Vector3 target = driveDir * (mag * speed * leanSpeedMult);

                // Carve existing grounded forward speed smoothly along newFwd so feet never skid sideways/backwards!
                if (curSpd > 0.2f)
                {
                    Vector3 carved = newFwd * curSpd;
                    hVel = Vector3.Lerp(hVel, carved, 1f - MathF.Exp(-18f * dt));
                }

                bool braking = target.LengthSquared() < hVel.LengthSquared() - 1e-3f;
                float accel = braking ? MathF.Max(6f, cfg.MgsvDecel) : MathF.Max(6f, cfg.MgsvAccel);
                if (!braking && curSpd < 1.2f && mag > 0.1f) accel *= 1.35f;
                accel = MathF.Min(accel, GripLimit(move));
                hVel = LaneMath.MoveTowards(hVel, target, accel * dt);
            }
        }
        else
        {
            move.SustainedTurnTime = MathF.Max(0f, move.SustainedTurnTime - dt * 3.0f);
            move.LeanTurnIntensity *= MathF.Exp(-bleedRate * dt);
            float decel = MathF.Min(MathF.Max(6f, cfg.MgsvDecel), GripLimit(move));
            hVel = LaneMath.MoveTowards(hVel, Vector3.Zero, decel * dt);
            if (hVel.LengthSquared() < 0.0025f) hVel = Vector3.Zero;
        }

        move.GroundPush = dt > 1e-5f ? (hVel - before) / dt : Vector3.Zero;
        move.HasGroundPush = move.GroundPush.LengthSquared() > 1e-4f;
    }

    /// <summary>
    /// Overgrowth movement (retained for compatibility with legacy unit tests).
    /// </summary>
    public static void OvergrowthFree(ref CombatMovementComponent move, in MovementIntent intent, Vector3 wish, Vector3 up, float speed, float dt, ref Vector3 hVel)
    {
        move.TurningInPlace = false;
        float mag = Math.Clamp(intent.Move.Length(), 0f, 1f);
        Vector3 target = wish * (mag * speed);
        // Grounded crawl & posture transitions move smoothly on elbows/knees/hands without upright InstantPush snaps!
        if (move.Mode == MovementMode.Crawl || move.PostureTransition != PostureTransition.None)
        {
            float crawlRate = target.LengthSquared() < hVel.LengthSquared() ? 8.5f : 5.5f;
            hVel = LaneMath.MoveTowards(hVel, target, crawlRate * dt);
            move.GroundPush = target.LengthSquared() > 1e-4f ? (target - hVel) / MathF.Max(dt, 1e-3f) : Vector3.Zero;
            move.HasGroundPush = target.LengthSquared() > 1e-4f;
            if (target == Vector3.Zero && hVel.LengthSquared() < 0.0025f) hVel = Vector3.Zero;
            return;
        }
        if (!move.Grounded || move.InCombat || move.SquaredUp || move.PushAccel <= 0f)
        {
            hVel = LaneMath.MoveTowards(hVel, target, Rate(move, hVel.Length(), target.Length()) * dt);
            return;
        }
        float limit = target.Length() < hVel.Length() - 1e-3f && move.BrakeAccel > 0f ? move.BrakeAccel : move.PushAccel;
        limit = MathF.Min(limit, GripLimit(move));
        Vector3 wanted = (target - hVel) / dt;
        float size = wanted.Length();
        if (size > limit) wanted *= limit / size;
        move.GroundPush = wanted;
        move.HasGroundPush = true;
        float square = wanted.LengthSquared();
        if (square < 1e-6f) { hVel = target; return; }
        // The push the present lean gives: gravity x tan(lean), the way the body tips.
        float lean = move.Tilt.Length();
        float progress = 0f;
        if (lean > 1e-3f)
        {
            Vector3 forward = Forward(up, move.Yaw);
            Vector3 left = -Vector3.Normalize(Vector3.Cross(forward, up));
            Vector3 tipped = (forward * move.Tilt.X + left * move.Tilt.Y) / lean;
            float push = GravityOf(move) * MathF.Tan(MathF.Min(lean, 60f) * MathF.PI / 180f);
            progress = Math.Clamp(Vector3.Dot(tipped, wanted) * push / square, 0f, 1f);
        }
        float instant = Math.Clamp(move.InstantPush, 0f, 1f);
        hVel += wanted * ((instant + (1f - instant) * progress) * dt);
        // Clean stop snap: avoid 15+ frames of microscopic exponential braking tail when coming to rest.
        if (target == Vector3.Zero && size <= limit && hVel.LengthSquared() < 0.0025f)
            hVel = Vector3.Zero;
    }

    /// <summary>What pulls on the body, with a little left where nothing does, since pushes are divided by it.</summary>
    public static float GravityOf(in CombatMovementComponent move) => (move.Gravity > 0f ? move.Gravity : 18f) * MathF.Max(0.05f, move.Weight);

    private static float GripLimit(in CombatMovementComponent move) => move.Grip > 0f ? move.Grip * GravityOf(move) : float.MaxValue;

    /// <summary>
    /// The body's reactions to its own motion. With <see cref="CombatMovementComponent.VelocityFacing"/> it turns toward
    /// the way it is <em>actually</em> going (sliding along a wall, along the wall), or from rest toward the push; out of a
    /// fight no faster than the sideways push can bend its path (push / speed: quick when slow, wide when fast).
    /// Every character lines up with the push of its feet: a spring toward atan(acceleration / gravity) in the body's
    /// frame, up to <see cref="CombatMovementComponent.MaxTilt"/>, on the ground and along a wall alike. Fights do not lean
    /// into their moves. Rolls and flips own the body's rotation, so the tilt springs back to 0.
    /// </summary>
    public static void StepFacingAndTilt(ref CombatMovementComponent move, Vector3 hVel, Vector3 up, float dt, bool aimingGun = false)
    {
        const float deg = MathF.PI / 180f;
        float groundSpeed = hVel.Length();
        bool upright = move.Maneuver == Maneuver.None;
        bool onWall = move.Mode == MovementMode.WallRun;
        bool fight = move.InCombat || move.SquaredUp;
        bool crawling = move.Mode == MovementMode.Crawl || move.CrawlHeld || move.PostureTransition != PostureTransition.None;
        bool inLocoAction = move.LocoAction != LocomotionAction.None;
        float prevYaw = move.Yaw;
        // When grounded & unlocked with live WishDirection, StepMgsvGroundMove (upright) and the 50/50 crawl block
        // in Step (crawling) already steer move.Yaw cleanly. Keep velocity-chasing fallback here for airborne or standalone tests.
        bool mgsvAlreadySteered = move.VelocityFacing && move.Grounded && move.WishDirection.LengthSquared() > 0.01f
            && (!crawling || move.PostureTransition == PostureTransition.None);
        if (!mgsvAlreadySteered && !aimingGun && move.VelocityFacing && upright && !onWall && !move.HoldFacing && !move.SquaredUp && !move.Intent.FaceLook && !inLocoAction)
        {
            // Never turn toward a braking GroundPush when decelerating to a stop (braking points 180 deg opposite travel
            // and used to spin move.Yaw toward one side as hVel dropped below FacingMinSpeed!). Only fall back to
            // GroundPush when actively pushing from rest (move keys held and starting/accelerating, not braking).
            bool pushingFromRest = move.Intent.Move.LengthSquared() >= 0.01f
                && (groundSpeed < 0.05f || Vector3.Dot(move.GroundPush, hVel) >= 0f);
            Vector3 toward = groundSpeed > move.FacingMinSpeed ? hVel : (pushingFromRest ? move.GroundPush : Vector3.Zero);
            if (toward.LengthSquared() > 1e-4f)
            {
                Vector3 curFwd = Forward(up, move.Yaw);
                Vector3 towardDir = Vector3.Normalize(toward);
                if (crawling && move.PostureTransition == PostureTransition.None)
                {
                    // 50/50 Hemisphere Prone & Supine Crawl Facing:
                    // - Front 50% (Dot >= -0.05): HEAD turns smoothly toward travel direction (crawl forward)
                    // - Rear 50%  (Dot <  -0.05): LEGS turn smoothly toward travel direction (-towardDir), crawling BACKWARDS
                    //   without spinning the entire body 180° to point the head backward!
                    bool rearHemisphere = Vector3.Dot(towardDir, curFwd) < -0.05f;
                    Vector3 faceDir = rearHemisphere ? -towardDir : towardDir;
                    float rate = 145f * deg;
                    float delta = LaneMath.WrapAngle(YawOf(up, faceDir) - move.Yaw);
                    move.Yaw += Math.Clamp(delta, -rate * dt, rate * dt);
                }
                else
                {
                    float rate = move.FacingTurnRate * deg;
                    float delta = LaneMath.WrapAngle(YawOf(up, towardDir) - move.Yaw);
                    move.Yaw += Math.Clamp(delta, -rate * dt, rate * dt);
                }
            }
        }

        // MGSV Centrifugal Cornering Bank (rad): wide turns stay neutral (TPP); tight circles lean clearly inward!
        float targetBank = 0f;
        if (!crawling && !inLocoAction && upright && move.Grounded && groundSpeed > 1.2f)
        {
            if (move.LeanTurnIntensity > 0.01f)
            {
                targetBank = Math.Clamp(-move.LeanTurnSign * move.LeanTurnIntensity * 0.24f, -0.26f, 0.26f);
            }
            else
            {
                float yawRate = dt > 1e-5f ? LaneMath.WrapAngle(move.Yaw - prevYaw) / dt : 0f;
                if (MathF.Abs(yawRate) > 1.9f)
                    targetBank = Math.Clamp(-yawRate * groundSpeed / MathF.Max(6f, GravityOf(move)) * 0.34f, -0.26f, 0.26f);
            }
        }
        move.CornerBankRad += (targetBank - move.CornerBankRad) * (1f - MathF.Exp(-10f * dt));

        Vector3 accel = dt > 1e-5f ? (hVel - move.LastGroundVelocity) / dt : Vector3.Zero;
        if (move.HasGroundPush) accel = move.GroundPush;
        move.LastGroundVelocity = hVel;
        Vector3 forward = Forward(up, move.Yaw);
        Vector3 left = -Vector3.Normalize(Vector3.Cross(forward, up)); // +X of the body is its left
        Vector2 want = Vector2.Zero;
        // In a fight or while crawling/transitioning postures/sliding, suppress upright running acceleration lean.
        if (upright && !crawling && !inLocoAction && (move.Grounded || onWall) && !move.InCombat)
        {
            if (!move.SquaredUp)
            {
                var push = new Vector2(Vector3.Dot(accel, forward), Vector3.Dot(accel, left));
                float size = push.Length();
                // Scale tilt down for normal walking and cap subtly for sprints (no exaggerated 35° pitching).
                float speedScale = Math.Clamp(groundSpeed / MathF.Max(1f, move.RunSpeed), 0.3f, 1f);
                if (size > 1e-4f) want = push / size * MathF.Min(move.MaxTilt, MathF.Atan(size / GravityOf(move)) / deg * 0.45f * speedScale);
            }
            if (move.Grounded) want += move.LeanOffset + move.BalanceLean + move.WorkLean;
        }
        float x = move.Tilt.X, vx = move.TiltVelocity.X, y = move.Tilt.Y, vy = move.TiltVelocity.Y;
        Asswipe.Shared.Animation.SpringDamper.Step(ref x, ref vx, want.X, move.TiltFrequency, move.TiltDamping, dt);
        Asswipe.Shared.Animation.SpringDamper.Step(ref y, ref vy, want.Y, move.TiltFrequency, move.TiltDamping, dt);
        float lim = MathF.Max(1f, move.MaxTilt) * 1.5f;
        move.Tilt = new Vector2(Math.Clamp(x, -lim, lim), Math.Clamp(y, -lim, lim));
        move.TiltVelocity = new Vector2(vx, vy);
        if (!float.IsFinite(move.Tilt.X) || !float.IsFinite(move.Tilt.Y)) { move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero; }
    }

    /// <summary>
    /// Over-the-shoulder free movement. The keys push toward the camera's forward/right (the aim yaw).
    /// <list type="bullet">
    /// <item>Unlocked: the body (root and pelvis) turns toward the way it moves at <see cref="CombatMovementComponent.MoveTurnRate"/>;
    /// standing still it keeps its facing (the look twists the upper body, see LookAnimationSystem).</item>
    /// <item>Locked (<see cref="CombatStance.IsLocked"/>: aiming, guarding, swinging): the body stays on the aim. Moving
    /// within 90 degrees of the aim, the pelvis turns toward the motion by up to <see cref="CombatMovementComponent.MaxPelvisOffset"/>;
    /// moving away from it, the character backpedals (slower) with the pelvis toward the aim, turned off it by up to the
    /// same limit the other way, so the hips read the direction of travel while the chest holds the aim. A hysteresis band
    /// around 90 degrees keeps a pure strafe from flipping between the two. Standing still it turns on the spot to the aim.</item>
    /// </list>
    /// </summary>
    private void CameraRelativeFree(Entity entity, ref CombatMovementComponent move, MovementIntent intent, Vector3 up, float speed, float dt, ref Vector3 hVel)
    {
        const float deg = MathF.PI / 180f;
        var aim = entity.Get<AimComponent>();
        bool locked = CombatStance.IsLocked(entity);
        Vector3 camFwd = Forward(up, aim.Yaw);
        Vector3 camRight = Vector3.Normalize(Vector3.Cross(camFwd, up));
        Vector2 m = intent.Move;
        if (m.LengthSquared() > 1f) m = Vector2.Normalize(m);
        Vector3 wish = camFwd * m.Y + camRight * m.X;
        float mag = wish.Length();
        if (mag < 0.1f)
        {
            _backpedal.Remove(entity);
            hVel = LaneMath.MoveTowards(hVel, Vector3.Zero, Rate(move, hVel.Length(), 0f) * dt);
            if (locked) FollowLookFree(entity, ref move, intent, up, dt);
            else move.TurningInPlace = false;
            return;
        }

        move.TurningInPlace = false;
        Vector3 dir = wish / mag;
        float moveYaw = YawOf(up, dir);
        float targetYaw = moveYaw;
        float spd = speed;
        if (locked)
        {
            float rel = LaneMath.WrapAngle(moveYaw - aim.Yaw);
            bool back = _backpedal.GetValueOrDefault(entity);
            if (!back && MathF.Abs(rel) > 100f * deg) back = true;
            else if (back && MathF.Abs(rel) < 80f * deg) back = false;
            _backpedal[entity] = back;
            if (back)
            {
                rel = LaneMath.WrapAngle(rel - MathF.PI);
                spd = MathF.Min(speed, move.WalkSpeed * move.BackpedalSpeed);
            }
            float limit = move.MaxPelvisOffset * deg;
            targetYaw = aim.Yaw + Math.Clamp(rel, -limit, limit);
        }
        else _backpedal.Remove(entity);

        if (!move.HoldFacing && !move.SquaredUp) // off a wall the facing holds until landing (no righting toward the keys mid-air); squared up it faces the target
        {
            float rateDeg = MathF.Min(move.MoveTurnRate, ComputeStanceGaitTurnRateDeg(in move, hVel.Length(), speed));
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(targetYaw - move.Yaw), -rateDeg * deg * dt, rateDeg * deg * dt);
        }
        hVel = LaneMath.MoveTowards(hVel, dir * mag * spd, Rate(move, hVel.Length(), mag * spd) * dt);
    }

    /// <summary>
    /// Computes the MGSV-style stance- and gait-differentiated heading turn rate (deg/s):
    /// <list type="bullet">
    /// <item><b>Crouch Walk / Idle</b>: deliberate stealth turning (~175°/s) rising to nimble Crouch Run (~245°/s).</item>
    /// <item><b>Upright Walk</b>: controlled tactical turning (~310°/s).</item>
    /// <item><b>Upright Jog</b>: agile responsive peak turning (~430°/s).</item>
    /// <item><b>Upright Run / Sprint</b>: heavier high-momentum carving turn (~255°/s).</item>
    /// </list>
    /// </summary>
    public static float ComputeStanceGaitTurnRateDeg(in CombatMovementComponent move, float currentSpeed, float targetSpeed)
    {
        float ws = MathF.Max(0.8f, move.WalkSpeed > 0.1f ? move.WalkSpeed : 2.2f);
        float rs = MathF.Max(ws + 1.0f, move.RunSpeed > ws ? move.RunSpeed : 7.8f);
        float jogSpeed = ws + (rs - ws) * 0.48f;
        float effSpd = MathF.Max(MathF.Max(0f, currentSpeed), MathF.Max(0f, targetSpeed) * 0.65f);
        float c = Math.Clamp(move.Crouch, 0f, 1f);

        // Upright Walk -> Jog (agile peak!) -> Run/Sprint (heavy momentum curve!)
        float walkToJog = Math.Clamp((effSpd - ws * 0.90f) / MathF.Max(0.5f, jogSpeed - ws * 0.90f), 0f, 1f);
        walkToJog = walkToJog * walkToJog * (3f - 2f * walkToJog);
        float jogToRun = Math.Clamp((effSpd - jogSpeed * 0.92f) / MathF.Max(0.5f, rs - jogSpeed * 0.92f), 0f, 1f);
        jogToRun = jogToRun * jogToRun * (3f - 2f * jogToRun);
        float uprightRate = float.Lerp(float.Lerp(310f, 430f, walkToJog), 255f, jogToRun);

        // Crouch Walk (~175°/s) -> Crouch Run (~245°/s): grounded, never spins on a dime!
        float crouchJog = Math.Clamp((effSpd - ws * 0.85f) / MathF.Max(0.5f, 3.55f - ws * 0.85f), 0f, 1f);
        crouchJog = crouchJog * crouchJog * (3f - 2f * crouchJog);
        float crouchRate = float.Lerp(175f, 245f, crouchJog);

        return float.Lerp(uprightRate, crouchRate, c);
    }

    /// <summary>
    /// Speed cap for this frame: walking pace, building up to the run speed over <see cref="CombatMovementComponent.RunRampTime"/>
    /// (smoothstep) while run is held and the character is moving, draining back over RunRampDownTime otherwise.
    /// </summary>
    public static float RampedSpeed(ref CombatMovementComponent move, in MovementIntent intent, float dt)
    {
        bool running = intent.Run && intent.Move.LengthSquared() > 0.01f;
        float up = move.RunRampTime > 1e-3f ? dt / move.RunRampTime : 1f;
        float down = move.RunRampDownTime > 1e-3f ? dt / move.RunRampDownTime : 1f;
        move.RunRamp = Math.Clamp(move.RunRamp + (running ? up : -down), 0f, 1f);
        float t = move.RunRamp * move.RunRamp * (3f - 2f * move.RunRamp);
        return move.WalkSpeed + (move.RunSpeed - move.WalkSpeed) * t;
    }

    /// <summary>
    /// Velocity change rate (m/s^2): <see cref="CombatMovementComponent.Acceleration"/> to speed up or turn, the gentler
    /// <see cref="CombatMovementComponent.Deceleration"/> to slow down on the ground (a run eases to a stop), a quarter of
    /// the acceleration in the air.
    /// </summary>
    public static float Rate(in CombatMovementComponent move, float currentSpeed, float targetSpeed)
    {
        if (!move.Grounded) return move.Acceleration * 0.25f;
        return targetSpeed < currentSpeed - 1e-3f && move.Deceleration > 0f ? move.Deceleration : move.Acceleration;
    }

    /// <summary>True while a locked character moves away from its aim (backpedalling).</summary>
    public bool IsBackpedalling(Entity entity) => _backpedal.GetValueOrDefault(entity);

    /// <summary>Which way along the track (+1 / -1) the character's aim points, or 0 if it has no aim or it points across.</summary>
    private static int AimFacing(Entity entity, in TrackFrame frame, Vector3 up)
    {
        if (!entity.Has<AimComponent>()) return 0;
        var aim = entity.Get<AimComponent>();
        if (!aim.Initialized) return 0;
        float along = Vector3.Dot(Forward(up, aim.Yaw), frame.Along);
        return MathF.Abs(along) < 0.05f ? 0 : along > 0f ? 1 : -1;
    }

    /// <summary>Launches a contextual Stage 5A parkour vault from a validated <see cref="VaultCandidate"/>.</summary>
    public static void StartVault(ref CombatMovementComponent move, Vector3D<double> pos, float entrySpeed, in VaultCandidate c)
    {
        move.Mode = MovementMode.Vault;
        move.VaultKind = c.Kind;
        move.VaultTime = 0f;
        move.VaultDuration = MathF.Max(0.20f, c.Duration);
        move.VaultMirror = c.Mirror;
        move.VaultObstacleHeight = c.ObstacleHeight;
        move.VaultObstacleDepth = c.ObstacleDepth;
        move.VaultEntrySpeed = MathF.Max(2.2f, entrySpeed);
        move.VaultAnchorWorld = c.HandAnchorWorld;
        move.VaultStartPos = pos;
        move.VaultEndPos = c.ExitWorld;
        move.VaultForward = c.VaultForward;
        move.VaultNormal = c.FrontNormal;
        move.Grounded = false;
        move.JumpPhase = JumpPhase.None;
        move.LocoAction = LocomotionAction.None;
        move.Maneuver = Maneuver.None;
        move.Crouch = 0f;
        move.CrouchVelocity = 0f;
    }

    private void StepVault(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, in ProceduralMotionConfigComponent cfg, float dt)
    {
        move.VaultTime += dt;
        float u = move.VaultPhase;
        float s = u * u * (3f - 2f * u);
        Vector3D<double> nextPos = move.VaultStartPos + (move.VaultEndPos - move.VaultStartPos) * s;
        float arcLift = MathF.Sin(u * MathF.PI) * 0.08f;
        nextPos += (up * arcLift).ToDouble();

        Vector3 delta = (nextPos - pos).ToFloat();
        move.Velocity = dt > 1e-4f ? delta / dt : move.VaultForward * move.VaultEntrySpeed;
        move.Yaw = YawOf(up, move.VaultForward);
        move.Grounded = false;
        transform.Position = nextPos;
        transform.Rotation = Orientation(up, move.Yaw);

        if (entity.Has<ProceduralLocomotionComponent>())
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            loco.MoveSpeed = 0f;
            loco.PendingTravel = 0f;
            loco.CycleLengthOverride = 0f;
        }

        if (u >= 1f)
        {
            float retain = Math.Clamp(cfg.VaultSpeedRetention > 0.4f ? cfg.VaultSpeedRetention : 0.94f, 0.55f, 1.08f);
            float kindMult = move.VaultKind switch
            {
                VaultKind.Kong => 1.04f,
                VaultKind.Speed => 1.00f,
                VaultKind.Dash => 0.96f,
                VaultKind.Lazy => 0.88f,
                _ => 0.82f,
            };
            float exitSpd = MathF.Max(move.WalkSpeed * 0.9f, move.VaultEntrySpeed * retain * kindMult);
            Vector3 exitVel = move.VaultForward * exitSpd;

            bool hasExitFloor = Core.WorldQuery.RaycastWorld(nextPos + (up * 0.45f).ToDouble(), -up, 0.80f, out var hit)
                && Vector3.Dot(hit.Normal, up) > 0.55f;
            if (hasExitFloor)
            {
                nextPos += (up * (0.45f - hit.Distance)).ToDouble();
                transform.Position = nextPos;
                move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
                move.Grounded = true;
                move.JumpPhase = JumpPhase.None;
            }
            else
            {
                move.Mode = MovementMode.Airborne;
                move.Grounded = false;
                move.JumpPhase = JumpPhase.Descent;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffSpeed = exitSpd;
            }
            move.Velocity = exitVel;
            move.VaultKind = VaultKind.None;
            move.VaultTime = 0f;
        }
    }

    /// <summary>Enters Stage 5B horizontal bar swing/laché, vertical corner pole whip, or vertical pole climb.</summary>
    public static void StartPoleSwing(ref CombatMovementComponent move, Vector3D<double> pos, Vector3 up, Vector3 hVel, float vUp, in PoleCandidate c)
    {
        move.Mode = MovementMode.PoleSwing;
        move.PoleAnchorWorld = c.AnchorWorld;
        move.PoleAxis = c.Axis;
        move.PoleSwingForward = c.SwingForward;
        move.PoleSide = c.Side;
        move.PoleClimbTravel = 0f;
        move.PoleKipPhase = 0f;
        move.Grounded = false;
        move.JumpPhase = JumpPhase.None;
        move.LocoAction = LocomotionAction.None;
        move.Maneuver = Maneuver.None;

        if (!c.IsVertical)
        {
            move.PoleKind = PoleActionKind.HorizontalSwing;
            float fwdSpd = Vector3.Dot(hVel, c.SwingForward);
            // Convert incoming linear momentum into initial pendulum angular velocity omega = v / L (L ~ 1.05 m)!
            move.PoleAngle = -0.35f;
            move.PoleAngularVel = Math.Clamp(fwdSpd / 1.05f, -5.5f, 6.5f);
            if (MathF.Abs(move.PoleAngularVel) < 1.2f) move.PoleAngularVel = 1.8f;
            move.Yaw = YawOf(up, c.SwingForward);
        }
        else
        {
            float spd = hVel.Length();
            if (spd >= 2.8f)
            {
                move.PoleKind = PoleActionKind.VerticalCornerWhip;
                Vector3 fromPole = (pos - c.AnchorWorld).ToFloat();
                fromPole -= up * Vector3.Dot(fromPole, up);
                move.PoleAngle = fromPole.LengthSquared() > 1e-4f ? MathF.Atan2(fromPole.X, fromPole.Z) : 0f;
                // Preserve running tangential speed as angular spin around vertical pole (r ~ 0.44m)!
                Vector3 radDir = new(MathF.Sin(move.PoleAngle), 0f, MathF.Cos(move.PoleAngle));
                Vector3 tanDir = Vector3.Cross(up, radDir);
                float tanSpd = Vector3.Dot(hVel, tanDir);
                float spinDir = tanSpd >= 0f ? 1f : -1f;
                move.PoleAngularVel = spinDir * Math.Clamp(spd / 0.44f, 4.5f, 11.5f);
            }
            else
            {
                move.PoleKind = PoleActionKind.VerticalPoleClimb;
                move.PoleAngle = 0f;
                move.PoleAngularVel = 0f;
            }
        }
    }

    private void StepPoleSwing(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, Vector3 wish, in MovementIntent intent, float dt)
    {
        const float barL = 1.05f;
        const float whipR = 0.44f;
        float g = move.Gravity * MathF.Max(0.25f, move.Weight);

        if (move.PoleKind == PoleActionKind.HorizontalKipUp)
        {
            move.PoleKipPhase += dt / 0.46f;
            float u = Math.Clamp(move.PoleKipPhase, 0f, 1f);
            float s = u * u * (3f - 2f * u);
            Vector3D<double> topPos = move.PoleAnchorWorld + (up * 0.08f + move.PoleSwingForward * 0.30f).ToDouble();
            Vector3D<double> hangPos = move.PoleAnchorWorld - (up * 1.85f).ToDouble();
            pos = hangPos + (topPos - hangPos) * s;
            transform.Position = pos;
            transform.Rotation = Orientation(up, YawOf(up, move.PoleSwingForward));
            if (u >= 1f)
            {
                move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
                move.PoleKind = PoleActionKind.None;
                move.Grounded = true;
                move.Crouch = 0.75f;
                move.Velocity = move.PoleSwingForward * (move.WalkSpeed * 0.7f);
                move.PoleCooldown = 0.35f;
            }
            return;
        }

        if (move.PoleKind == PoleActionKind.HorizontalSwing)
        {
            // Driven physical pendulum with active hollow-to-arch kip pumping (Fukuda / AcroMonk / SwingBot)!
            float pumpInput = Math.Clamp(Vector3.Dot(wish, move.PoleSwingForward), -1f, 1f);
            // Pump energy when swinging in same direction near bottom dead center!
            float pumpTorque = MathF.Abs(move.PoleAngle) < 0.75f ? pumpInput * 6.5f * MathF.Sign(move.PoleAngularVel == 0f ? 1f : move.PoleAngularVel) * MathF.Sign(pumpInput == 0f ? 1f : pumpInput) : 0f;
            if (MathF.Abs(pumpInput) > 0.2f && MathF.Abs(move.PoleAngle) < 0.65f)
                pumpTorque = MathF.Sign(move.PoleAngularVel == 0f ? pumpInput : move.PoleAngularVel) * 5.8f * MathF.Abs(pumpInput);
            else
                pumpTorque = 0f;

            float alpha = -(g / barL) * MathF.Sin(move.PoleAngle) - 0.55f * move.PoleAngularVel + pumpTorque;
            move.PoleAngularVel = Math.Clamp(move.PoleAngularVel + alpha * dt, -7.2f, 7.2f);
            move.PoleAngle = Math.Clamp(move.PoleAngle + move.PoleAngularVel * dt, -1.35f, 1.35f);

            // Hang character root cleanly beneath the overhead bar along the pendulum arc!
            Vector3 offset = move.PoleSwingForward * (MathF.Sin(move.PoleAngle) * barL) - up * (MathF.Cos(move.PoleAngle) * barL + 0.90f);
            pos = move.PoleAnchorWorld + offset.ToDouble();
            Vector3 tangent = move.PoleSwingForward * MathF.Cos(move.PoleAngle) + up * MathF.Sin(move.PoleAngle);
            move.Velocity = tangent * (move.PoleAngularVel * barL);
            move.Yaw = YawOf(up, move.PoleSwingForward);
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);

            // Bar Kip-Up onto beam when pushing forward near high upswing!
            if (intent.Move.Y > 0.65f && move.PoleAngle > 0.72f && move.PoleAngularVel > 0.5f && intent.Run)
            {
                move.PoleKind = PoleActionKind.HorizontalKipUp;
                move.PoleKipPhase = 0f;
                return;
            }
            // Laché Ballistic Release on Space!
            if (intent.Jump)
            {
                Vector3 launch = move.Velocity;
                float boostFwd = MathF.Max(4.2f, MathF.Abs(Vector3.Dot(launch, move.PoleSwingForward)) * 1.18f);
                float boostUp = Math.Clamp(Vector3.Dot(launch, up) + 2.6f, 3.0f, 6.8f);
                move.Velocity = move.PoleSwingForward * boostFwd + up * boostUp;
                move.Mode = MovementMode.Airborne;
                move.PoleKind = PoleActionKind.None;
                move.JumpPhase = JumpPhase.Ascent;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffSpeed = boostFwd;
                move.PoleCooldown = 0.35f;
                return;
            }
            if (intent.Duck)
            {
                move.Mode = MovementMode.Airborne;
                move.PoleKind = PoleActionKind.None;
                move.JumpPhase = JumpPhase.Descent;
                move.PoleCooldown = 0.35f;
            }
            return;
        }

        if (move.PoleKind == PoleActionKind.VerticalCornerWhip)
        {
            move.PoleAngle += move.PoleAngularVel * dt;
            move.PoleAngularVel *= MathF.Exp(-1.65f * dt); // Gentle rotational friction around pole
            Vector3 rad = new(MathF.Sin(move.PoleAngle), 0f, MathF.Cos(move.PoleAngle));
            Vector3 tan = Vector3.Cross(up, rad) * MathF.Sign(move.PoleAngularVel);
            pos = new Vector3D<double>(move.PoleAnchorWorld.X + rad.X * whipR, pos.Y, move.PoleAnchorWorld.Z + rad.Z * whipR);
            float linSpd = MathF.Abs(move.PoleAngularVel) * whipR;
            move.Velocity = tan * linSpd;
            move.Yaw = YawOf(up, tan);
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);

            // Release at ANY corner angle on Space or when wish aligns away from pole -> preserves ~92% whip speed!
            bool releaseRequested = intent.Jump || (wish.LengthSquared() > 0.25f && Vector3.Dot(Vector3.Normalize(wish), tan) > 0.72f && MathF.Abs(move.PoleAngularVel) < 8.5f);
            if (releaseRequested)
            {
                move.Velocity = tan * MathF.Max(3.6f, linSpd * 0.94f) + up * (intent.Jump ? 3.8f : 0.8f);
                move.Mode = MovementMode.Airborne;
                move.PoleKind = PoleActionKind.None;
                move.JumpPhase = JumpPhase.Ascent;
                move.JumpPhaseTime = 0f;
                move.JumpTakeoffSpeed = linSpd;
                move.PoleCooldown = 0.42f;
                return;
            }
            if (linSpd < 1.35f)
            {
                move.PoleKind = PoleActionKind.VerticalPoleClimb;
                move.PoleAngularVel = 0f;
            }
            return;
        }

        // Vertical Pole Climb & Tactical Fireman Slide!
        bool sliding = intent.Duck;
        move.PoleKind = sliding ? PoleActionKind.VerticalPoleSlide : PoleActionKind.VerticalPoleClimb;
        float vClimb = sliding ? -4.8f : intent.Move.Y * 2.1f;
        move.PoleClimbTravel += vClimb * dt;
        pos += (up * (vClimb * dt)).ToDouble();
        move.Velocity = up * vClimb;

        // Rotate facing smoothly around pole with A/D!
        if (MathF.Abs(intent.Move.X) > 0.1f)
            move.Yaw += intent.Move.X * 2.4f * dt;
        Vector3 faceFwd = Forward(up, move.Yaw);
        pos = new Vector3D<double>(move.PoleAnchorWorld.X - faceFwd.X * 0.28, pos.Y, move.PoleAnchorWorld.Z - faceFwd.Z * 0.28);
        transform.Position = pos;
        transform.Rotation = Orientation(up, move.Yaw);

        // Floor landing check when climbing/sliding down!
        if (vClimb < -0.1f && Core.WorldQuery.RaycastWorld(pos + (up * 0.45f).ToDouble(), -up, 0.52f, out var pFloor) && Vector3.Dot(pFloor.Normal, up) > 0.55f)
        {
            pos += (up * (0.45f - pFloor.Distance)).ToDouble();
            transform.Position = pos;
            move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
            move.PoleKind = PoleActionKind.None;
            move.Grounded = true;
            move.Velocity = Vector3.Zero;
            move.PoleCooldown = 0.35f;
            return;
        }
        // Kick-off from vertical pole on Space!
        if (intent.Jump)
        {
            Vector3 kickDir = wish.LengthSquared() > 0.04f ? Vector3.Normalize(wish) : -faceFwd;
            move.Velocity = kickDir * 4.4f + up * 4.8f;
            move.Yaw = YawOf(up, kickDir);
            move.Mode = MovementMode.Airborne;
            move.PoleKind = PoleActionKind.None;
            move.JumpPhase = JumpPhase.Ascent;
            move.JumpPhaseTime = 0f;
            move.PoleCooldown = 0.40f;
        }
    }

}
