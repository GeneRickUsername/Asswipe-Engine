using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Movement;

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

    /// <summary>Capsule-ish body radius used for wall collision (m).</summary>
    public float BodyRadius = 0.3f;
    /// <summary>Character height used for wall probes (m above the feet).</summary>
    public float ProbeHeight = 1.0f;
    /// <summary>Longest drop the ground probe looks for (m). No ground within it: the character falls (on planets, whose
    /// terrain colliders stream in, it keeps its height instead).</summary>
    public float GroundSearch = 60f;

    /// <summary>
    /// Lanes are a local zone in the arena: a character is on a track only within this margin (m) beyond its outer lanes
    /// (and inside its length). Everywhere else is free (arena) movement.
    /// </summary>
    public float LaneCaptureMargin = 0.6f;
    /// <summary>Within this distance (m) outside the capture zone, a free character is drawn onto the track...</summary>
    public float LanePullRange = 2.5f;
    /// <summary>...at up to this speed (m/s), unless it is moving away.</summary>
    public float LanePullSpeed = 1.8f;
    public float WallCooldown = 0.25f;

    private readonly QueryDescription _movers = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly QueryDescription _tracks = new QueryDescription().WithAll<LaneTrackComponent, TransformComponent>();
    private readonly QueryDescription _zones = new QueryDescription().WithAll<FreeRoamZoneComponent, TransformComponent>();
    private readonly QueryDescription _planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    private readonly List<Entity> _entities = new();
    private readonly List<(Vector3D<double> Origin, Quaternion Rotation, LaneTrackComponent Track)> _trackList = new();
    private readonly List<(Vector3D<double> Center, Quaternion Rotation, Vector3 HalfExtents)> _zoneList = new();
    private readonly List<(Vector3D<double> Center, double Radius)> _planetList = new();
    private readonly Dictionary<Entity, float> _wallCooldowns = new();
    /// <summary>Time left on a jump's wall window: a jump pressed short of a wall still runs on it once the body reaches it.</summary>
    private readonly Dictionary<Entity, float> _wallJumpWindow = new();
    /// <summary>The wall a run just ended on (its normal): it is not caught again until the feet touch the ground, so a
    /// run that ends does not re-start on the same wall a moment later (the stop-start "jank").</summary>
    private readonly Dictionary<Entity, Vector3> _spentWall = new();

    private bool Spent(Entity entity, Vector3 normal) =>
        _spentWall.TryGetValue(entity, out var spent) && Vector3.Dot(spent, normal) > 0.9f;
    private const float WallJumpWindow = 0.7f;
    private readonly Dictionary<Entity, bool> _laneAxisHeld = new();
    private readonly Dictionary<Entity, float> _hopSpeed = new();
    private readonly Dictionary<Entity, bool> _leftLane = new();
    /// <summary>Each track's end behaviour with Auto resolved (parallel to <see cref="_trackList"/>).</summary>
    private readonly List<(LaneEndMode Min, LaneEndMode Max)> _trackEnds = new();
    private readonly List<(Vector3 Center, Quaternion Rotation, Vector3 HalfExtents)> _zonesRelative = new();
    /// <summary>Characters that walked off an Arena end and move freely until they come back onto the track.</summary>
    private readonly Dictionary<Entity, bool> _arenaRelease = new();
    /// <summary>Characters that hopped off the side of a track: free until they are outside its capture zone.</summary>
    private readonly HashSet<Entity> _sideExit = new();
    private readonly Dictionary<Entity, bool> _backpedal = new();
    /// <summary>Last frame's Roll key per character (a roll starts on the press).</summary>
    private readonly Dictionary<Entity, bool> _rollWasHeld = new();
    /// <summary>Down, the quick get-up waits for a fresh press: keys still held from before the fall must be let go first.</summary>
    private readonly Dictionary<Entity, bool> _getUpArmed = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        if (dt <= 0f) return;

        _trackList.Clear();
        Core.World.Query(in _tracks, (ref LaneTrackComponent track, ref TransformComponent t) =>
            _trackList.Add((t.Position, t.Rotation, track)));
        _zoneList.Clear();
        Core.World.Query(in _zones, (ref FreeRoamZoneComponent zone, ref TransformComponent t) =>
            _zoneList.Add((t.Position, t.Rotation, zone.HalfExtents)));
        _trackEnds.Clear();
        foreach (var (origin, rotation, track) in _trackList)
        {
            _zonesRelative.Clear();
            foreach (var (c, r, h) in _zoneList) _zonesRelative.Add(((c - origin).ToFloat(), r, h));
            _trackEnds.Add((LaneMath.ResolveEnd(track, Vector3.Zero, rotation, -1, _zonesRelative),
                            LaneMath.ResolveEnd(track, Vector3.Zero, rotation, +1, _zonesRelative)));
        }
        _planetList.Clear();
        Core.World.Query(in _planets, (ref PlanetComponent p, ref TransformComponent t) =>
            _planetList.Add((t.WorldMatrix.GetTranslation().LengthSquared > 1e-6 ? t.WorldMatrix.GetTranslation() : t.Position, p.Radius)));

        _entities.Clear();
        Core.World.Query(in _movers, (Entity e) => _entities.Add(e));

        foreach (var entity in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(entity)) continue;
            // A client only simulates what it owns: replicated characters move by server snapshots, except the one it
            // controls (predicted locally, corrected by ClientPacketConsumerSystem).
            if (!Core.IsServer && entity.Has<NetworkIdComponent>() && !entity.Has<PredictedLocallyComponent>()) continue;
            Step(entity, dt);
            // Structural change last, after every ref into the entity is done.
            if (!entity.Has<TransformDirtyComponent>()) AddComponent(entity, new TransformDirtyComponent());
        }
        Bump(dt);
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
    public float BumperRadiusOf(in CombatMovementComponent m) =>
        (BumperRadius + Math.Clamp(m.WeaponBumperReach * BumperWeaponShare, 0f, BumperWeaponMax)) * Math.Clamp(m.BumperScale, 0.3f, 1f);

    private readonly List<(Entity E, Vector3D<double> Pos, Vector3 Up, float Mass, bool Ours)> _bumpers = new();

    /// <summary>
    /// Characters moved kinematically and nothing kept them apart, so two could walk into (and through) each other. Each
    /// overlapping pair is pushed apart across the ground, split by mass (all of it onto ours when the other one is a
    /// replicated character this client does not simulate), and the closing part of their velocities is removed.
    /// </summary>
    private void Bump(float dt)
    {
        _bumpers.Clear();
        foreach (var e in _entities)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CombatMovementComponent>() || !e.Has<TransformComponent>() || IsDisabled(e)) continue;
            var pos = e.Get<TransformComponent>().Position;
            bool ours = Core.IsServer || !e.Has<NetworkIdComponent>() || e.Has<PredictedLocallyComponent>();
            _bumpers.Add((e, pos, UpAt(pos), MathF.Max(1f, e.Get<CombatMovementComponent>().Mass), ours));
        }
        for (int i = 0; i < _bumpers.Count; i++)
            for (int j = i + 1; j < _bumpers.Count; j++)
            {
                var a = _bumpers[i]; var b = _bumpers[j];
                if (!a.Ours && !b.Ours) continue;
                // Each side's bumper is the body plus its weapon's reach, tightened by a clinch.
                float reach = BumperRadiusOf(a.E.Get<CombatMovementComponent>()) + BumperRadiusOf(b.E.Get<CombatMovementComponent>());
                Vector3 d = (b.Pos - a.Pos).ToFloat();
                Vector3 up = a.Up;
                float vertical = Vector3.Dot(d, up);
                if (MathF.Abs(vertical) > BumperHeight) continue;
                Vector3 across = d - up * vertical;
                float dist = across.Length();
                if (dist >= reach) continue;
                Vector3 n;
                if (dist > 1e-4f) n = across / dist;
                else
                {
                    // Exactly on top of each other: split along any direction on the ground (stable per pair).
                    n = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ));
                }
                float push = (reach - dist) * Math.Clamp(BumperStiffness, 0f, 1f);
                float shareA = a.Ours && b.Ours ? b.Mass / (a.Mass + b.Mass) : a.Ours ? 1f : 0f;
                float shareB = 1f - shareA;
                if (shareA > 0f) Shove(a.E, -n * push * shareA, -n);
                if (shareB > 0f) Shove(b.E, n * push * shareB, n);
                _bumpers[i] = (a.E, a.E.Get<TransformComponent>().Position, a.Up, a.Mass, a.Ours);
                _bumpers[j] = (b.E, b.E.Get<TransformComponent>().Position, b.Up, b.Mass, b.Ours);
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
        ref var move = ref entity.Get<CombatMovementComponent>();
        ref var transform = ref entity.Get<TransformComponent>();
        Vector3D<double> pos = transform.Position;
        Vector3 up = UpAt(pos);

        if (!move.Initialized) Initialize(entity, ref move, transform, up);

        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();
        if (IsDisabled(entity))
        {
            // Knocked down: the roll key, jump or any movement asks HitReactionSystem for a quick get-up (Overgrowth).
            // A key still held from before the fall (running into the hit) does not count: the body would pop straight
            // back up and walk on as if it never went down. Let go, then press.
            bool asking = move.Intent.Roll || move.Intent.Jump || move.Intent.Move.LengthSquared() > 0.25f;
            bool wasDown = move.Mode == MovementMode.Disabled;
            bool armed = wasDown && _getUpArmed.GetValueOrDefault(entity);
            if (!asking) armed = true;
            _getUpArmed[entity] = armed;
            move.GetUpRequested = armed && asking;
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
        }

        move.EvadeTime = MathF.Max(0f, move.EvadeTime - dt);
        move.DashCooldownLeft = MathF.Max(0f, move.DashCooldownLeft - dt);
        if (_wallCooldowns.TryGetValue(entity, out float wc)) _wallCooldowns[entity] = wc - dt;
        if (_wallJumpWindow.TryGetValue(entity, out float wjw)) { if (wjw - dt <= 0f) _wallJumpWindow.Remove(entity); else _wallJumpWindow[entity] = wjw - dt; }

        // Where are we: track + zone.
        int trackIndex = move.VelocityFacing ? -1 : NearestTrack(pos); // Overgrowth movement: free everywhere
        if (_sideExit.Contains(entity))
        {
            if (trackIndex < 0) _sideExit.Remove(entity);
            else trackIndex = -1; // still leaving the track sideways
        }
        bool inZone = InZone(pos);
        bool wasReleased = _arenaRelease.GetValueOrDefault(entity);
        bool released = UpdateArenaRelease(entity, pos, trackIndex);
        bool free = trackIndex < 0 || inZone || released;
        // Ran off an Arena end: keep going the same way while the key that took us there stays held.
        if (released && !wasReleased && trackIndex >= 0 && !move.InFreeZone && MathF.Abs(move.Intent.Move.X) > 0.1f)
        {
            move.ArenaCarry = MathF.Sign(move.Intent.Move.X);
            var along = Vector3.Transform(Vector3.UnitX, _trackList[trackIndex].Rotation);
            move.ArenaCarryYaw = YawOf(up, along * move.ArenaCarry);
        }
        if (!free) move.ArenaCarry = 0;
        bool enteredLane = move.InFreeZone && !free;
        move.InFreeZone = free;
        TrackFrame frame = trackIndex >= 0 ? TrackFrame.From(_trackList[trackIndex].Rotation, _trackList[trackIndex].Track) : default;
        Vector3 trackRel = trackIndex >= 0 ? (pos - _trackList[trackIndex].Origin).ToFloat() : Vector3.Zero;
        if (enteredLane)
        {
            move.TargetLane = move.Lane = frame.NearestLane(frame.Project(trackRel).Across);
            _hopSpeed[entity] = move.LaneSwitchSpeed;
        }

        Vector3 forward = Forward(up, move.Yaw);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, up));
        // Getting up off the floor: the keys wait until the body is up in the crouch.
        if (move.GetUpKind != GetUpKind.None)
        {
            move.GetUpTime += dt;
            if (move.GetUpTime >= move.GetUpHold + move.GetUpRise) move.GetUpKind = GetUpKind.None;
            else { move.Intent.Move = Vector2.Zero; move.Intent.Jump = false; move.Intent.Roll = false; move.Velocity = Vector3.Zero; }
        }

        float vUp = Vector3.Dot(move.Velocity, up);
        Vector3 hVel = move.Velocity - up * vUp;
        // On a curved planet "up" turns a little as the character moves; don't let that leak into a vertical speed.
        if (move.Grounded && move.Mode != MovementMode.WallRun && MathF.Abs(vUp) < 0.5f) vUp = 0f;
        var intent = move.Intent;
        move.GetUpRequested = false;

        // Ctrl, Overgrowth-style: a press while running is a ground roll, in the air a flip; otherwise holding it crouches
        // (and moving crouched sneaks). Held through a roll's end or a landing, the character comes out crouched.
        bool rollPressed = intent.Roll && !_rollWasHeld.GetValueOrDefault(entity);
        float groundSpeed0 = hVel.Length();
        bool runRoll = rollPressed && move.Grounded && groundSpeed0 >= move.RollRunSpeed;
        if (intent.Roll && move.Maneuver is not (Maneuver.Roll or Maneuver.AirFlip) && !runRoll) intent.Duck = true;
        float speed = RampedSpeed(ref move, intent, dt) * Math.Clamp(move.SpeedFactor, 0.05f, 1f);
        speed *= ActionSpeedScale(entity, ref intent, move.Crouch);
        // Agility: footwork speed (the square root, so a fast fighter is quicker on its feet without sprinting like a car).
        speed *= MathF.Sqrt(Asswipe.Shared.Components.Body.AttributesComponent.AgilityOf(entity));
        // Pain and brain damage slow the feet (NerveSystem; multiplies with the rest).
        speed *= Asswipe.Shared.Components.Body.NerveComponent.MoveScaleOf(entity);

        // The direction the keys push this frame (unit, ground plane; zero with nothing held). Overgrowth movement reads them
        // relative to the camera; everything else relative to the body (tank) or the track.
        Vector3 wish = WishDirection(entity, in move, intent, up, forward, right, free, frame);

        // ------------------------------------------------------------------ ledge hang / climb
        if (move.Mode is MovementMode.LedgeHang or MovementMode.LedgeClimb)
        {
            move.SquaredUp = false;
            StepLedge(entity, ref move, ref transform, pos, up, wish, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        // ------------------------------------------------------------------ climbing
        if (move.Mode == MovementMode.Climb)
        {
            move.SquaredUp = false;
            StepClimb(entity, ref move, ref transform, pos, up, intent, dt);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        // Grip (block / climb held) only catches edges: a ledge whose top the hands reach, from the ground (pushing into
        // the wall), in the air or off a wall run. It hangs there (shimmy, pull up, drop). Flat walls are not climbed: the
        // free climb below is switched off (StartClimb and StepClimb are kept for later).
        if (intent.Grip && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Airborne or MovementMode.WallRun
            && !_ledgeCooldowns.ContainsKey(entity) && TryGripEdge(pos, up, forward, wish, in move, out float gripTop, out Vector3 gripNormal, out float gripDist)
            && (gripTop >= move.HangHeight - 0.35f || PushesUp(intent, wish, -gripNormal))) // a low edge (a mantle) only when going up
        {
            move.SquaredUp = false;
            GrabLedge(ref move, ref pos, up, gripTop, gripNormal, gripDist, PushesUp(intent, wish, -gripNormal));
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);
            if (hasLoco) { ref var l = ref entity.Get<ProceduralLocomotionComponent>(); l.MoveSpeed = 0f; l.PendingTravel = 0f; l.CycleLengthOverride = 0f; }
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        /* Free climbing on any wall (switched off: grip catches edges only).
        if (intent.Grip && move.Maneuver == Maneuver.None && move.Mode is MovementMode.Free or MovementMode.Lane or MovementMode.Airborne or MovementMode.WallRun
            && !_climbCooldowns.ContainsKey(entity) && TryStartClimb(pos, up, forward, wish, in move, out var climbWall))
        {
            StartClimb(ref move, ref pos, up, climbWall);
            transform.Position = pos;
            transform.Rotation = Orientation(up, move.Yaw);
            _rollWasHeld[entity] = move.Intent.Roll;
            move.Intent.Jump = false;
            return;
        }
        */
        if (_climbCooldowns.TryGetValue(entity, out float cc)) { if (cc - dt <= 0f) _climbCooldowns.Remove(entity); else _climbCooldowns[entity] = cc - dt; }
        if (_ledgeCooldowns.TryGetValue(entity, out float lc)) { if (lc - dt <= 0f) _ledgeCooldowns.Remove(entity); else _ledgeCooldowns[entity] = lc - dt; }

        // ------------------------------------------------------------------ ground roll (Ctrl while running)
        bool canAct = move.Mode != MovementMode.WallRun && move.Maneuver == Maneuver.None && move.DashCooldownLeft <= 0f;
        if (canAct && move.Grounded)
        {
            Vector3 facingDir = free ? forward : frame.Along * move.Facing;
            if (move.PendingRoll)
            {
                // Out of a quick get-up: roll clear the way the player pushed (on the lane: along it), else back away.
                Vector2 m = move.GetUpMove;
                Vector3 dir = free ? forward * m.Y + right * m.X : frame.Along * m.X;
                if (dir.LengthSquared() < 0.01f) dir = -facingDir;
                StartRoll(ref move, Vector3.Normalize(dir), MathF.Max(hVel.Length(), move.RollMinSpeed + 1f), forward, right, fromCrouch: false);
                move.PendingRoll = false;
                move.GetUpMove = Vector2.Zero;
            }
            else if (runRoll)
            {
                // Ctrl while running: roll the way the keys push (any angle to the body: the pose mixes the front and side
                // tucks by it), or the way the body is going with nothing held.
                Vector3 dir = wish.LengthSquared() > 0.01f ? wish : Vector3.Normalize(hVel);
                StartRoll(ref move, dir, hVel.Length(), forward, right, fromCrouch: false);
            }
        }

        // Space with a side key in a fight: the leap, a quick hop to that side (the player's own move, any time).
        if (canAct && move.Grounded && move.InCombat && intent.Jump && MathF.Abs(intent.Move.X) > 0.5f)
        {
            Vector3 side = free ? right : frame.Across;
            StartManeuver(ref move, Maneuver.Leap, side * MathF.Sign(intent.Move.X), move.LeapDistance, move.LeapTime);
            // A hop off the ground (LeapHeight up, at the body's gravity). It can get out of a blow's way, but the body is
            // not invulnerable while it does: no evade frames.
            float hop = MathF.Sqrt(2f * MathF.Max(0f, move.Gravity) * move.LeapHeight);
            AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * hop));
            move.Grounded = false;
            move.Mode = MovementMode.Airborne;
            intent.Jump = false;
            move.Intent.Jump = false;
        }

        // Ctrl in the air: a flip (forward the way we fly, or to the side), with extra air control to adjust the landing.
        // Overgrowth: the flip goes the way the keys push (forward, back, sideways or between), else the way we fly.
        if (rollPressed && !move.Grounded && move.Mode == MovementMode.Airborne && move.Maneuver == Maneuver.None)
        {
            // The air roll ignores the keys: it turns the way the body flies (or faces, flying straight up or down).
            Vector3 dir = hVel.LengthSquared() > 0.25f ? Vector3.Normalize(hVel) : (free ? forward : frame.Along * move.Facing);
            StartRoll(ref move, dir, hVel.Length(), forward, right, fromCrouch: false);
            move.Maneuver = Maneuver.AirFlip;
            move.FlipFromRoll = false;
            move.EvadeTime = MathF.Max(move.EvadeTime, move.FlipTime * 0.5f);
        }

        // ------------------------------------------------------------------ horizontal intent
        float acrossVel = 0f;
        if (move.Maneuver == Maneuver.AirFlip)
        {
            // The flip winds up (a short dip backwards), eases into the turn and out of it toward the landing; the body keeps
            // its flight and can be steered a little toward the landing.
            move.RollPhase = MathF.Min(1f, move.RollPhase + dt / MathF.Max(0.15f, move.FlipTime));
            move.RollAngle = 360f * FlipCurve(move.RollPhase, move.FlipAnticipation);
            /* No steering from the keys mid air roll (it keeps the flight it set off with).
            hVel += wish * Math.Clamp(intent.Move.Length(), 0f, 1f) * move.FlipAirControl * dt;
            */
            if (move.RollPhase >= 1f) { move.RollAngle = 360f; EndManeuver(ref move); move.DashCooldownLeft = 0f; }
        }
        else if (move.Maneuver == Maneuver.Roll)
        {
            // Ground roll: one turn at its speed (bleeding off toward the slowest roll), the way it set off; no steering.
            // Out of the roll: ease toward the speed the keys ask for (a sneak with Ctrl held, a stop with nothing held).
            float exit = intent.Roll ? MathF.Min(speed, move.WalkSpeed * 0.35f) : speed * Math.Clamp(intent.Move.Length(), 0f, 1f);
            float rollSpeed = StepRoll(ref move, intent, exit, dt);
            Vector3 dir = move.ManeuverDirection;
            if (!free)
            {
                // On a lane: along the track (the lane glide below does any hop across).
                float a = Vector3.Dot(dir, frame.Along);
                dir = MathF.Abs(a) > 0.2f ? frame.Along * MathF.Sign(a) : Vector3.Zero;
            }
            hVel = dir * rollSpeed + (free ? Vector3.Zero : frame.Across * Vector3.Dot(hVel, frame.Across));
        }
        else if (move.Maneuver == Maneuver.Leap)
        {
            hVel = move.ManeuverDirection * LeapSpeed(move.LeapDistance, move.LeapTime, move.ManeuverTime);
        }
        else if (move.Mode == MovementMode.WallRun)
        {
            // keep the wall-run velocity
        }
        else if (move.VelocityFacing)
        {
            OvergrowthFree(ref move, intent, wish, up, speed, dt, ref hVel);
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

        // ------------------------------------------------------------------ jump / wall moves
        Vector3D<double> chest = pos + (up * ProbeHeight).ToDouble();
        if (intent.Jump)
        {
            if (move.Mode == MovementMode.WallRun)
            {
                // Wall jump: out from the wall and up; a head-on climb flips the character around.
                Vector3 n = move.WallNormal;
                Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
                hVel = n * move.WallJumpOutSpeed + tangent;
                vUp = move.WallJumpUpSpeed;
                // The body keeps the facing it had on the wall (no snap round); it stays held through the air.
                move.HoldFacing = true;
                move.Mode = MovementMode.Airborne;
                move.WallRunTime = 0f;
                _spentWall[entity] = n;
                _wallCooldowns[entity] = WallCooldown;
                _leftLane[entity] = !free; // ride the jump off the lane; land back on the nearest lane
            }
            else if (move.Maneuver != Maneuver.AirFlip && TryWallRunStart(chest, wish, forward, hVel, intent, in move, speed, out var runWall, out float into) && !Spent(entity, runWall.Normal))
            {
                // A jump at a wall the body runs (or presses) toward: run on it, up it as much as the run came at it head-on.
                if (move.Grounded) vUp = MathF.Max(vUp, move.JumpSpeed * 0.75f); // the jump's own kick: even a walk scrambles a body-height up
                move.Grounded = false;
                StartWallRun(entity, ref move, runWall.Normal, into, ref hVel, ref vUp);
            }
            else if (move.Grounded)
            {
                // An impulse: the take-off adds to the velocity (a jump off something rising goes higher).
                AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * move.JumpSpeed));
                move.Grounded = false;
                move.Mode = MovementMode.Airborne;
                _wallJumpWindow[entity] = WallJumpWindow;
            }
        }
        else if (move.Mode == MovementMode.Airborne && move.Maneuver != Maneuver.AirFlip && _wallJumpWindow.ContainsKey(entity) && _wallCooldowns.GetValueOrDefault(entity) <= 0f
                 && TryWallRunStart(chest, wish, forward, hVel, intent, in move, speed, out var lateWall, out float lateInto) && !Spent(entity, lateWall.Normal))
        {
            // The jump was pressed a few steps short of the wall: take the wall as the body reaches it, from any angle.
            _wallJumpWindow.Remove(entity);
            StartWallRun(entity, ref move, lateWall.Normal, lateInto, ref hVel, ref vUp);
        }

        // Mid air roll a wall is not run on: it is hit (a crash, below).
        if (move.Mode == MovementMode.Airborne && move.Maneuver != Maneuver.AirFlip && _wallCooldowns.GetValueOrDefault(entity) <= 0f && hVel.Length() >= move.WallRunMinSpeed)
        {
            // Side wall run: moving fast, roughly parallel to a wall within reach.
            Vector3 dir = Vector3.Normalize(hVel);
            Vector3 side = Vector3.Normalize(Vector3.Cross(dir, up));
            foreach (var probe in new[] { side, -side, dir })
            {
                if (!TryWall(chest, probe, out var wall)) continue;
                if (MathF.Abs(Vector3.Dot(dir, wall.Normal)) > 0.6f) continue; // glancing: head-on runs need a jump press
                if (Spent(entity, wall.Normal)) continue; // this run already ended on it
                StartWallRun(entity, ref move, wall.Normal, MathF.Max(0f, Vector3.Dot(hVel, -wall.Normal)), ref hVel, ref vUp);
                break;
            }
        }

        // Ledge grab: in the air (or running up a wall head-on), facing a wall whose top is within the hands' reach, with
        // the grip (right mouse) held: nothing is grabbed by itself.
        if (move.LedgeGrab && intent.Grip && move.Maneuver == Maneuver.None && !_ledgeCooldowns.ContainsKey(entity)
            && (move.Mode == MovementMode.Airborne || (move.Mode == MovementMode.WallRun && move.WallIsFront)) && !move.Grounded)
        {
            Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : forward;
            if (Vector3.Dot(hVel, toward) > -0.5f && TryLedge(pos, up, toward, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist)
                && (top >= move.HangHeight - 0.35f || PushesUp(intent, wish, -ledgeNormal)))
            {
                GrabLedge(ref move, ref pos, up, top, ledgeNormal, ledgeDist, PushesUp(intent, wish, -ledgeNormal));
                transform.Position = pos;
                transform.Rotation = Orientation(up, move.Yaw);
                if (hasLoco) { ref var l = ref entity.Get<ProceduralLocomotionComponent>(); l.MoveSpeed = 0f; l.PendingTravel = 0f; l.CycleLengthOverride = 0f; }
                _rollWasHeld[entity] = move.Intent.Roll;
                move.Intent.Jump = false;
                return;
            }
        }

        float gravityScale = 1f;
        if (move.Mode == MovementMode.WallRun)
        {
            move.WallRunTime += dt;
            Vector3 n = move.WallNormal;
            bool stillOnWall = TryWall(chest, -n, out var wall, BodyRadius + 0.9f) && Vector3.Dot(wall.Normal, n) > 0.8f;
            Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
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
            UpdateWallDirection(ref move, tangent, vUp);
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
                _wallCooldowns[entity] = WallCooldown;
                _spentWall[entity] = n;
            }
            else
            {
                // Lighter on a run along the wall, heavier going straight up it, anything between a blend.
                gravityScale = float.Lerp(move.WallRunGravityScale, move.WallClimbGravityScale, move.WallVertical);
                // The wall only holds the body up while it is moving fast along it: as the run slows, gravity eases back to
                // full and the run sags down the wall until it comes off. (Full hold from 1.5x WallRunMinSpeed, none at 0.5x.)
                if (!move.WallIsFront)
                {
                    float carried = MathF.Sqrt(tangent.LengthSquared() + MathF.Max(0f, vUp) * MathF.Max(0f, vUp)); // speed along and up it
                    float hold = Math.Clamp((carried - move.WallRunMinSpeed * 0.5f) / MathF.Max(0.1f, move.WallRunMinSpeed), 0f, 1f);
                    hold = hold * hold * (3f - 2f * hold);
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
        if (!move.Grounded || move.Mode is MovementMode.Airborne or MovementMode.WallRun)
            vUp -= move.Gravity * gravityScale * dt;

        if (move.Mode != MovementMode.WallRun)
        {
            Vector3 before = hVel;
            hVel = CollideWalls(pos, up, hVel, dt, move.WallClearance);
            // A slam: mid air roll any real hit, otherwise a high-speed one, ragdolls the body (FallSystem).
            float lost = (before - hVel).Length();
            bool flipping = move.Maneuver == Maneuver.AirFlip && !move.Grounded;
            // The probes slow the body over a few frames as it closes on a wall, so a hit is any real loss this frame,
            // judged by the speed it came in at.
            if (move.CrashSpeed > 0f && (flipping ? lost > 0.05f : lost > 0.3f && before.Length() > move.CrashSpeed))
            {
                move.Crashed = true;
                move.CrashVelocity = hVel - (before - hVel) * 0.3f + up * vUp;
                // The wall's normal is the way it pushed back (the speed it took out of the body).
                Vector3 taken = before - hVel;
                move.CrashNormal = taken.LengthSquared() > 1e-8f ? -Vector3.Normalize(taken) : Vector3.Zero;
                move.CrashImpactVelocity = before + up * vUp;
                // A flip is left as it is: the ragdoll takes the body from the turned pose (ending it here snapped the body
                // upright for the frame the ragdoll was built from). Knocked down, the turn is cleared next frame.
            }
        }
        Vector3 pull = free && !move.VelocityFacing && move.Grounded && move.Maneuver == Maneuver.None && !_sideExit.Contains(entity) ? LanePull(pos, hVel) : Vector3.Zero;
        pos += ((hVel + pull) * dt + up * (vUp * dt)).ToDouble();
        if (move.Mode != MovementMode.WallRun) pos = Depenetrate(pos, up, move.WallClearance, ref hVel);

        // Ground.
        bool wasGrounded = move.Grounded;
        float fallSpeed = MathF.Max(0f, -vUp);
        float probeStart = move.StepHeight + 0.5f;
        var probeOrigin = pos + (up * probeStart).ToDouble();
        Vector3 groundNormal = up;
        if (Core.WorldQuery.RaycastWorld(probeOrigin.ToFloat(), -up, probeStart + GroundSearch, out var ground))
        {
            if (ground.Normal.LengthSquared() > 1e-6f) groundNormal = ground.Normal;
            float height = probeStart - ground.Distance; // + = feet below the surface
            float snap = wasGrounded && vUp <= 0.1f ? move.StepHeight : 0.02f;
            if (height >= -snap && vUp <= 0.1f && height <= move.StepHeight + 0.05f)
            {
                pos += (up * height).ToDouble();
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
        else if (_planetList.Count > 0)
        {
            // On a planet, nothing below means its terrain colliders have not streamed in yet: hold the height.
            move.Grounded = true;
            if (vUp < 0f) vUp = 0f;
        }
        else
        {
            // Off the edge of the world: keep falling (FallSystem turns a long fall into a flailing ragdoll).
            move.Grounded = false;
        }
        move.FallTime = !move.Grounded && vUp < -1f ? move.FallTime + dt : move.Grounded ? 0f : move.FallTime;
        if (move.Grounded) { _spentWall.Remove(entity); move.HoldFacing = false; }
        if (move.Mode is MovementMode.WallRun or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb) move.HoldFacing = false;

        if (move.Grounded && !wasGrounded && move.Maneuver == Maneuver.AirFlip && move.AirRollLandingCrashes && !move.FlipFromRoll
            && move.RollAngle < 358f && move.CrashSpeed > 0f)
        {
            // An air roll into the ground: the body hits it as a ragdoll would (FallSystem takes the impact and ragdolls it),
            // sliding on with most of its flight.
            move.Crashed = true;
            move.CrashNormal = groundNormal;
            move.CrashImpactVelocity = hVel - up * fallSpeed;
            move.CrashVelocity = hVel * 0.7f;
            // The turn carries on below as a ground roll from its angle: the ragdoll is built from that turned pose (and if
            // it cannot ragdoll, the roll is the landing).
        }
        if (move.Grounded && !wasGrounded && move.Maneuver == Maneuver.AirFlip)
        {
            // Touched down mid-flip: finish the turn as a ground roll from the angle it has reached (even the last few
            // degrees: with the slower 0.9 s flip a landing near the end is common, and ending there snapped it upright).
            if (move.RollAngle < 358f)
            {
                float angle = MathF.Max(0f, move.RollAngle);
                StartRoll(ref move, move.ManeuverDirection, MathF.Max(hVel.Length(), move.RollMinSpeed), forward, right, fromCrouch: false);
                move.RollPhase = InverseRollCurve(angle / 360f, move.RollEase);
                move.RollAngle = angle;
            }
            else EndManeuver(ref move);
        }
        if (move.Grounded && !wasGrounded)
        {
            // Landing: the knees take it through the crouch spring, then spring back up. A plain 1D spring: the landing
            // adds velocity to it (toward crouched) in proportion to the speed it came down at, and the spring does the rest.
            move.CrouchVelocity += fallSpeed * move.LandingCompression;
        }
        StepManeuver(ref move, dt);
        StepCrouch(ref move, intent, dt);

        if (move.Grounded)
        {
            move.Mode = free ? MovementMode.Free : MovementMode.Lane;
            if (_leftLane.GetValueOrDefault(entity) && trackIndex >= 0)
            {
                _leftLane[entity] = false;
                var rel = (pos - _trackList[trackIndex].Origin).ToFloat();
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
            var rel = (pos - _trackList[trackIndex].Origin).ToFloat();
            float along = Vector3.Dot(rel, frame.Along);
            var ends = _trackEnds[trackIndex];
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
        if (free && move.Mode != MovementMode.WallRun) move.Mode = move.Grounded ? MovementMode.Free : MovementMode.Airborne;

        // ------------------------------------------------------------------ write back
        transform.Position = pos;
        // Target override: close to another character the body squares up to them (after whatever turned it above), as
        // long as it is actively fighting: on its feet, free to turn, and doing nothing else. The keys still move it, so it
        // circles and backs off facing them. Not while running past or fleeing (above FaceTargetMaxSpeed), wall running, in
        // the air, rolling, getting up off the floor or reeling from a knockout (and never while down: see IsDisabled).
        move.SquaredUp = move.HasFaceTarget && free && move.Grounded && move.Maneuver == Maneuver.None
            && move.Mode is MovementMode.Free or MovementMode.Lane && !move.GettingUp && move.Woozy < 0.25f
            && hVel.Length() <= move.FaceTargetMaxSpeed;
        if (move.SquaredUp)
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
        StepFacingAndTilt(ref move, hVel, up, dt);
        transform.Rotation = Orientation(up, move.Yaw);

        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            bool onWall = move.Mode == MovementMode.WallRun;
            bool feetMoving = (move.Grounded && move.Maneuver is Maneuver.None) || onWall;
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
                loco.Reverse = loco.Reverse ? cos < 0.2f : cos < -0.2f;
            }
        }

        _rollWasHeld[entity] = move.Intent.Roll;
        // Edge-triggered intents are consumed.
        move.Intent.Jump = false;
    }

    /// <summary>Adds an impulse (N s) to the velocity: dv = J / m, split into the ground part and the up part.</summary>
    public static void AddImpulse(in CombatMovementComponent move, ref Vector3 hVel, ref float vUp, Vector3 up, Vector3 impulse)
    {
        Vector3 dv = impulse / MathF.Max(1f, move.Mass);
        float dUp = Vector3.Dot(dv, up);
        vUp = MathF.Max(vUp, 0f) + dUp; // a take-off from the ground: falling speed is not carried into it
        hVel += dv - up * dUp;
    }

    /// <summary>Starts a ball roll in <paramref name="direction"/> at the current speed (at least the slowest roll).</summary>
    public static void StartRoll(ref CombatMovementComponent move, Vector3 direction, float currentSpeed, Vector3 forward, Vector3 right, bool fromCrouch)
    {
        StartManeuver(ref move, Maneuver.Roll, direction, 0f, 0f);
        move.ManeuverLength = 0f; // open-ended: ends when released at an upright angle
        move.RollAngle = 0f;
        move.RollPhase = 0f;
        move.RollSpeed = Math.Clamp(currentSpeed, move.RollMinSpeed, move.RollMaxSpeed);
        // One turn, Overgrowth-style: speed / radius like a ball, but at least a brisk ~0.55 s turn at the slowest roll.
        float turnRate = MathF.Max(move.RollSpeed / MathF.Max(0.1f, move.RollRadius) * (180f / MathF.PI), 650f);
        move.RollDuration = 360f / turnRate;
        move.RollContinued = false;
        move.RollHeld = true;
        move.RollContinues = WillContinue(ref move);
        move.RollFromCrouch = fromCrouch;
        Vector3 d = move.ManeuverDirection;
        // +X is the body's left: heading 0 = forward over the head, +pi/2 = to the left.
        move.RollHeading = MathF.Atan2(Vector3.Dot(d, -right), Vector3.Dot(d, forward));
        move.EvadeTime = MathF.Max(move.EvadeTime, 0.35f);
    }

    /// <summary>
    /// One step of a ground roll: one turn over <see cref="CombatMovementComponent.RollDuration"/>, eased in and out
    /// (<see cref="CombatMovementComponent.RollEase"/>). Returns the ground speed: the roll speed bleeding toward the
    /// slowest roll, easing to <paramref name="exitSpeed"/> over the last third so the roll hands over without a jolt.
    /// </summary>
    public static float StepRoll(ref CombatMovementComponent move, in MovementIntent intent, float exitSpeed, float dt)
    {
        // Held Ctrl (or crouch, for a crouched side roll) means "come out crouched" (the crouch spring reads the held key).
        move.RollHeld = intent.Roll || (move.RollFromCrouch && intent.Duck);
        move.RollSpeed = MathF.Max(move.RollMinSpeed, move.RollSpeed - move.RollFriction * dt);
        if (move.RollDuration <= 1e-3f) move.RollDuration = 360f / 650f;
        float raw = move.RollPhase + dt / move.RollDuration;
        if (move.RollContinues && raw >= 1f && !move.RollHeld)
        {
            // Let go: the roll stops the moment the body is upright again and comes out in the crouch (the spring,
            // tucked low through the roll, stands it up from there).
            move.RollAngle = 360f;
            EndManeuver(ref move);
            move.CrouchHold = MathF.Max(move.CrouchHold, 0.12f);
            return move.RollSpeed + (MathF.Max(0f, exitSpeed) - move.RollSpeed) * 0.5f;
        }
        if (move.RollContinues && raw >= 1f)
        {
            // Still fast: no slowing for a get-up; the next turn starts where this one ends (the time left over this
            // step carries into it), at the speed the roll has now. A whole turn on is the same orientation.
            float left = (raw - 1f) * move.RollDuration;
            move.RollContinued = true;
            move.RollDuration = TurnDuration(in move, move.RollSpeed);
            move.RollContinues = WillContinue(ref move);
            raw = left / move.RollDuration;
        }
        move.RollPhase = MathF.Min(1f, raw);
        move.RollAngle = 360f * TurnCurve(move.RollPhase, move.RollEase, move.RollContinued, move.RollContinues, move.RollEndSlope);
        if (move.RollContinues) return move.RollSpeed;
        float outT = Math.Clamp((move.RollPhase - 0.66f) / 0.34f, 0f, 1f);
        float speed = move.RollSpeed + (MathF.Max(0f, exitSpeed) - move.RollSpeed) * (outT * outT * (3f - 2f * outT));
        if (move.RollPhase >= 1f) { move.RollAngle = 360f; EndManeuver(ref move); }
        return speed;
    }

    /// <summary>Whether the roll will still be at least <see cref="CombatMovementComponent.RollContinueSpeed"/> after this turn.</summary>
    public static bool WillContinue(ref CombatMovementComponent move)
    {
        float endSpeed = MathF.Max(move.RollMinSpeed, move.RollSpeed - move.RollFriction * move.RollDuration);
        move.RollEndSlope = move.RollDuration / TurnDuration(in move, endSpeed);
        // The ground roll lasts only while the roll key is held: held at the start of a turn, another follows it.
        return move.RollHeld;
        /* Speed-based continuation (a fast roll kept turning by itself), switched off:
        return move.RollContinueSpeed > 0f && endSpeed >= move.RollContinueSpeed;
        */
    }

    /// <summary>One turn's length (s) at <paramref name="speed"/>: speed / radius like a ball, at least a brisk ~0.55 s turn.</summary>
    public static float TurnDuration(in CombatMovementComponent move, float speed) =>
        360f / MathF.Max(speed / MathF.Max(0.1f, move.RollRadius) * (180f / MathF.PI), 650f);

    /// <summary>
    /// One turn of a (possibly multi-turn) roll as a cubic Hermite: the end slopes are 1 - ease where the roll starts or
    /// stops and, where it joins another turn, the ratio of the two turns' lengths (<paramref name="joinSlope"/>), so the
    /// turn rate runs on into the next turn: a chain of turns has no stop-and-go between them.
    /// </summary>
    public static float TurnCurve(float u, float ease, bool continuedFrom, bool continuesInto, float joinSlope = 1f)
    {
        u = Math.Clamp(u, 0f, 1f);
        float e = Math.Clamp(ease, 0f, 1f);
        float m0 = continuedFrom ? 1f : 1f - e, m1 = continuesInto ? Math.Clamp(joinSlope, 0.5f, 1.5f) : 1f - e;
        float u2 = u * u, u3 = u2 * u;
        return (u3 - 2f * u2 + u) * m0 + (-2f * u3 + 3f * u2) + (u3 - u2) * m1;
    }

    /// <summary>Ground roll turn curve: linear progress <paramref name="u"/> mixed toward smoothstep by <paramref name="ease"/>.</summary>
    public static float RollCurve(float u, float ease)
    {
        u = Math.Clamp(u, 0f, 1f);
        float smooth = u * u * (3f - 2f * u);
        return u + (smooth - u) * Math.Clamp(ease, 0f, 1f);
    }

    /// <summary>Progress at which <see cref="RollCurve"/> reaches <paramref name="value"/> (it is monotonic: bisection).</summary>
    public static float InverseRollCurve(float value, float ease)
    {
        value = Math.Clamp(value, 0f, 1f);
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (RollCurve(mid, ease) < value) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// <summary>
    /// Air flip turn curve (0..1 of the turn): a back-ease wind-up (dips below 0 by an amount set by
    /// <paramref name="anticipation"/>) easing into the turn over the first half, then easing out over the second, with the
    /// turn rate continuous where they meet.
    /// </summary>
    public static float FlipCurve(float u, float anticipation)
    {
        u = Math.Clamp(u, 0f, 1f);
        float s = MathF.Max(0f, anticipation);
        if (u < 0.5f)
        {
            float x = 2f * u;
            return 0.5f * x * x * ((s + 1f) * x - s);
        }
        float k = s + 3f; // matches the wind-up's slope at the midpoint
        return 0.5f + 0.5f * (1f - MathF.Pow(1f - (2f * u - 1f), k));
    }

    /// <summary>Length (s) of a registered <see cref="Asswipe.Shared.Animation.PoseChainPrototype"/>, or <paramref name="fallback"/>.</summary>
    public float ChainLength(string chainId, float fallback) =>
        Proto.TryIndex<PoseChainPrototype>(chainId) is { Steps.Count: > 0 } chain ? MathF.Max(0.05f, chain.Length) : fallback;

    public static void StartManeuver(ref CombatMovementComponent move, Maneuver kind, Vector3 direction, float distance, float length)
    {
        move.Maneuver = kind;
        move.ManeuverTime = 0f;
        move.ManeuverLength = MathF.Max(0.05f, length);
        move.ManeuverDirection = direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : Vector3.Zero;
        move.ManeuverDistance = distance;
    }

    public static void EndManeuver(ref CombatMovementComponent move)
    {
        move.Maneuver = Maneuver.None;
        move.ManeuverTime = 0f;
        move.DashCooldownLeft = move.DashCooldown;
    }

    /// <summary>Ground speed (m/s) of a leap <paramref name="time"/> seconds in: fast at the start, easing to a stop, covering <paramref name="distance"/> over <paramref name="length"/>.</summary>
    public static float LeapSpeed(float distance, float length, float time)
    {
        if (length <= 1e-3f || time >= length) return 0f;
        return 2f * distance / length * (1f - Math.Clamp(time / length, 0f, 1f));
    }

    private static void StepManeuver(ref CombatMovementComponent move, float dt)
    {
        if (move.Maneuver == Maneuver.None) return;
        move.ManeuverTime += dt;
        // A roll is open-ended (StepRoll ends it); rolling off an edge drops out of it into a fall.
        if (move.Maneuver == Maneuver.Roll) { if (!move.Grounded) RollOffLedge(ref move); return; }
        if (move.Maneuver == Maneuver.Leap)
        {
            // A leap lasts its time, then a short recovery before the next move.
            if (move.ManeuverTime >= move.ManeuverLength) { EndManeuver(ref move); move.DashCooldownLeft = move.LeapRecover; }
            return;
        }
        // The air flip ends after its turn, or becomes a roll on touch-down.
    }

    /// <summary>
    /// Rolled off an edge: the ground roll becomes an air roll (the flip) at the same angle, so the body keeps turning in
    /// the air, finishes the turn and then falls (or lands into a ground roll again if it touches down mid-turn).
    /// </summary>
    public static void RollOffLedge(ref CombatMovementComponent move)
    {
        float angle = Math.Clamp(move.RollAngle, 0f, 360f);
        move.Maneuver = Maneuver.AirFlip;
        move.FlipFromRoll = true;
        move.RollContinues = false;
        move.RollPhase = InverseFlipCurve(angle / 360f, move.FlipAnticipation);
        move.RollAngle = angle;
    }

    /// <summary>Progress at which <see cref="FlipCurve"/> reaches <paramref name="value"/> on its rising part (after the wind-up dip).</summary>
    public static float InverseFlipCurve(float value, float anticipation)
    {
        value = Math.Clamp(value, 0f, 1f);
        // The wind-up's lowest point: d/dx of x^2((s+1)x - s) = 0 at x = 2s / (3(s+1)), u = x / 2.
        float s = MathF.Max(0f, anticipation);
        float lo = s / (3f * (s + 1f)), hi = 1f;
        if (FlipCurve(lo, anticipation) >= value) return lo;
        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (FlipCurve(mid, anticipation) < value) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// <summary>The crouch spring's target: the held crouch, a ground roll (tucked low), an air flip (half way).</summary>
    public static float CrouchTarget(in CombatMovementComponent move, bool duckHeld) => move.Maneuver switch
    {
        Maneuver.Roll => 1f,
        Maneuver.AirFlip => 0.6f,
        _ => MathF.Min(1f, (duckHeld ? 1f : move.SquaredUp ? move.CombatStanceCrouch : 0f) + MathF.Max(0f, move.WoozyCrouch) + MathF.Max(0f, move.BodyCrouch)),
    };

    /// <summary>
    /// The idle <-> crouch spring-damper (Overgrowth): two parameters, stiffness (<see cref="CombatMovementComponent.CrouchFrequency"/>)
    /// and damping, give the easing in and follow-through a hand-made transition would have, for any standing and any
    /// crouching pose (idle, the walk cycles, the crouch walk). Landings are absorbed by the same spring: a landing pushes
    /// it down (<see cref="CombatMovementComponent.LandingPending"/>, spread over a short pulse) and it springs back up, so
    /// there is no landing animation and it works standing or running alike.
    /// </summary>
    private static void StepCrouch(ref CombatMovementComponent move, in MovementIntent intent, float dt)
    {
        if (move.LandingPending > 0f)
        {
            // Spread the landing kick: the share of what is left that this step's slice of the pulse carries.
            float pulse = MathF.Max(0.01f, move.LandingPulseTime);
            float share = move.LandingPending * Math.Clamp(dt / pulse, 0f, 1f) * 1.6f;
            share = MathF.Min(share, move.LandingPending);
            move.CrouchVelocity += share;
            move.LandingPending -= share;
            if (move.LandingPending < 1e-3f) move.LandingPending = 0f;
        }

        float target = CrouchTarget(move, intent.Duck);
        if (move.CrouchHold > 0f)
        {
            move.CrouchHold = MathF.Max(0f, move.CrouchHold - dt);
            target = 1f;
            // A get-up's hold letting go: release the spring with a push up, so the body springs off the crouch to its feet.
            if (move.CrouchHold <= 0f && move.GetUpSpring)
            {
                move.CrouchVelocity = -move.GetUpSpringKick;
                move.GetUpStanding = 0.9f;
                target = CrouchTarget(move, intent.Duck);
            }
        }
        if (move.CrouchHold <= 0f) move.GetUpSpring = false;
        move.CrouchRest = target;
        // Standing up out of a get-up: a softer spring, so the rise has a body's pace and a small bounce at the top.
        float frequency = move.CrouchFrequency;
        if (move.GetUpStanding > 0f)
        {
            move.GetUpStanding = MathF.Max(0f, move.GetUpStanding - dt);
            if (intent.Duck || move.Maneuver != Maneuver.None) move.GetUpStanding = 0f;
            else frequency = MathF.Min(frequency, move.GetUpStandFrequency);
        }
        Asswipe.Shared.Animation.SpringDamper.Step(ref move.Crouch, ref move.CrouchVelocity, target, frequency, move.CrouchDamping, dt);
        move.Crouch = Math.Clamp(move.Crouch, -0.25f, 1.3f);
    }

    /// <summary>
    /// Back on the feet after a ragdoll, a collapse or a faint: the body starts in the crouch (the recovery snapshot blends
    /// the ragdoll's pose into it) and the crouch spring stands it up. It is held crouched for <paramref name="settle"/>
    /// seconds (how long the snapshot takes to blend in) so the stand never stacks on that blend; <paramref name="quick"/>
    /// (the Overgrowth pop-up) stands straight away.
    /// </summary>
    public static void BeginGetUp(ref CombatMovementComponent move, bool quick, float settle = 0f, GetUpKind kind = GetUpKind.None)
    {
        move.Maneuver = Maneuver.None;
        move.Velocity = Vector3.Zero;
        move.Crouch = 1f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.GetUpKind = quick ? GetUpKind.None : kind;
        move.GetUpTime = 0f;
        // Face down or up: lying in that key while the ragdoll blends out, turning up off the floor into the crouch, then
        // the crouch spring stands the body. Without a kind: straight from the ragdoll's snapshot into the crouch.
        // The spring lets go at GetUpSpringAt of the rise (about 80%), so the stand overlaps the end of the turn up into the
        // crouch and the body springs off it instead of stopping in the crouch first.
        move.CrouchHold = quick ? 0f
            : move.GetUpKind != GetUpKind.None ? move.GetUpHold + move.GetUpRise * Math.Clamp(move.GetUpSpringAt, 0f, 1f)
            : MathF.Max(0f, settle) + 0.35f;
        move.GetUpSpring = !quick;
    }

    private void Initialize(Entity entity, ref CombatMovementComponent move, in TransformComponent transform, Vector3 up)
    {
        Vector3 f = Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        move.Yaw = YawOf(up, f);
        int track = NearestTrack(transform.Position);
        if (track >= 0)
        {
            var frame = TrackFrame.From(_trackList[track].Rotation, _trackList[track].Track);
            var rel = (transform.Position - _trackList[track].Origin).ToFloat();
            move.Lane = move.TargetLane = frame.NearestLane(frame.Project(rel).Across);
            move.Facing = Vector3.Dot(f, frame.Along) >= 0f ? 1 : -1;
        }
        move.InFreeZone = track < 0 || InZone(transform.Position) || UpdateArenaRelease(entity, transform.Position, track);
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
        float crouchScale = 1f - 0.65f * low;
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
        if (e.Has<DeadComponent>()) return true;
        if (e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().Staggered) return true;
        return false;
    }

    private readonly Dictionary<Entity, float> _ledgeCooldowns = new();
    /// <summary>Seconds after letting go of a ledge before the hands catch one again.</summary>
    public float LedgeCooldown = 0.45f;

    /// <summary>
    /// Finds a ledge in front: a wall face below its top, a walkable top within <see cref="CombatMovementComponent.LedgeMinHeight"/>
    /// .. <see cref="CombatMovementComponent.LedgeMaxHeight"/> above the feet, and open air just above the lip (not a slot
    /// under an overhang). <paramref name="top"/> is the top's height above the feet, <paramref name="normal"/> the face's
    /// outward normal (horizontal), <paramref name="distance"/> the horizontal distance from the body centre to the face.
    /// </summary>
    public bool TryLedge(Vector3D<double> pos, Vector3 up, Vector3 toward, in CombatMovementComponent move, out float top, out Vector3 normal, out float distance)
    {
        top = 0f; normal = Vector3.Zero; distance = 0f;
        toward -= up * Vector3.Dot(toward, up);
        if (toward.LengthSquared() < 1e-6f) return false;
        toward = Vector3.Normalize(toward);
        float reach = BodyRadius + 0.55f;

        // The face, a little under the lowest ledge we catch.
        var low = (pos + (up * MathF.Max(0.5f, move.LedgeMinHeight - 0.2f)).ToDouble()).ToFloat();
        if (!Core.WorldQuery.RaycastWorld(low, toward, reach, out var face) || MathF.Abs(Vector3.Dot(face.Normal, up)) > 0.5f) return false;
        Vector3 n = face.Normal - up * Vector3.Dot(face.Normal, up);
        if (n.LengthSquared() < 1e-6f) return false;
        n = Vector3.Normalize(n);
        Vector3 into = -n;
        float inDist = face.Distance * MathF.Max(0.2f, Vector3.Dot(toward, into));

        // Down onto the top just past the face.
        float above = move.LedgeMaxHeight + 0.25f;
        var origin = (pos + (up * above + into * (inDist + 0.12f)).ToDouble()).ToFloat();
        float span = above - move.LedgeMinHeight + 0.15f;
        if (!Core.WorldQuery.RaycastWorld(origin, -up, span, out var surface) || Vector3.Dot(surface.Normal, up) < 0.7f) return false;
        float h = above - surface.Distance;
        if (h < move.LedgeMinHeight || h > move.LedgeMaxHeight) return false;

        // The face goes all the way up to the lip (a ray in just under it hits the same wall), and nothing is just above it.
        var lipOrigin = (pos + (up * (h - 0.08f)).ToDouble()).ToFloat();
        if (!Core.WorldQuery.RaycastWorld(lipOrigin, into, inDist + 0.3f, out var lip) || Vector3.Dot(lip.Normal, n) < 0.7f) return false;
        var overOrigin = (pos + (up * (h + 0.15f)).ToDouble()).ToFloat();
        if (Core.WorldQuery.RaycastWorld(overOrigin, into, lip.Distance + 0.3f, out _)) return false;
        // Room to stand on top.
        var standOrigin = (pos + (up * (h + 0.05f) + into * (lip.Distance + 0.35f)).ToDouble()).ToFloat();
        if (Core.WorldQuery.RaycastWorld(standOrigin, up, 1.6f, out _)) return false;

        top = h;
        normal = n;
        distance = lip.Distance;
        return true;
    }

    /// <summary>Catches the ledge: faces it, hangs at <see cref="CombatMovementComponent.HangHeight"/> just off the face. A
    /// low ledge (top well under the hang height) is pulled up onto straight away, from where the body is.</summary>
    /// <summary>Whether the keys ask to go up an edge: forward held, or pushing into the wall.</summary>
    private static bool PushesUp(in MovementIntent intent, Vector3 wish, Vector3 into) =>
        intent.Move.Y > 0.7f || Vector3.Dot(wish, into) > 0.7f;

    private void GrabLedge(ref CombatMovementComponent move, ref Vector3D<double> pos, Vector3 up, float top, Vector3 normal, float distance, bool climbing)
    {
        Vector3 into = -normal;
        move.WallNormal = normal;
        move.WallIsFront = true;
        move.Yaw = YawOf(up, into);
        move.Velocity = Vector3.Zero;
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.Crouch = 0f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.LedgeTime = 0f; move.ShimmyVelocity = 0f; move.ClimbRise = 0f; move.ClimbForward = 0f;
        float hangDist = BodyRadius + 0.05f;
        if (top < move.HangHeight - 0.35f && climbing)
        {
            // A mantle: no hang, straight into the pull-up from here (only while the keys push up: otherwise it hangs).
            move.Mode = MovementMode.LedgeClimb;
            move.LedgeHeight = top;
            move.LedgeDistance = distance;
            return;
        }
        pos += (up * (top - move.HangHeight) + into * (distance - hangDist)).ToDouble();
        move.Mode = MovementMode.LedgeHang;
        move.LedgeHeight = move.HangHeight;
        move.LedgeDistance = hangDist;
    }

    /// <summary>
    /// Hanging: shimmy along the edge with the keys (relative to the camera, like walking), climb with Space or by pushing
    /// into the wall, let go with Ctrl/C or by pushing away. Climbing: up first, then over the lip, then standing on top
    /// out of a crouch (the crouch spring takes it from there).
    /// </summary>
    private void StepLedge(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, Vector3 wish, in MovementIntent intent, float dt)
    {
        Vector3 n = move.WallNormal, into = -n;
        Vector3 left = Vector3.Normalize(Vector3.Cross(up, into));
        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();
        move.Yaw = YawOf(up, into);
        move.Grounded = false;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.LedgeTime += dt;

        if (move.Mode == MovementMode.LedgeHang)
        {
            float push = Vector3.Dot(wish, into), away = Vector3.Dot(wish, n);
            if (intent.Duck || (away > 0.7f && move.LedgeTime > 0.25f))
            {
                // Let go.
                move.Mode = MovementMode.Airborne;
                move.Velocity = n * 1.2f;
                _ledgeCooldowns[entity] = LedgeCooldown;
            }
            else if ((intent.Move.Y > 0.7f || push > 0.7f) && move.LedgeTime > 0.2f) // the pull-up only when moving up
            {
                move.Mode = MovementMode.LedgeClimb;
                move.LedgeTime = 0f;
                move.ClimbRise = 0f; move.ClimbForward = 0f;
                move.ShimmyVelocity = 0f;
                move.Velocity = Vector3.Zero;
            }
            else
            {
                // Shimmy: the hands move along the edge only while the edge goes on that way.
                float target = Vector3.Dot(wish, left) * move.ShimmySpeed;
                if (MathF.Abs(target) > 1e-3f)
                {
                    bool goesOn = TryLedge(pos + (left * (MathF.Sign(target) * 0.35f)).ToDouble(), up, into, in move, out float aheadTop, out _, out _);
                    if (!goesOn || MathF.Abs(aheadTop - move.HangHeight) > 0.25f) target = 0f;
                }
                float accel = 8f * dt;
                move.ShimmyVelocity += Math.Clamp(target - move.ShimmyVelocity, -accel, accel);
                pos += (left * (move.ShimmyVelocity * dt)).ToDouble();
                move.LedgeTravel += move.ShimmyVelocity * dt;

                // Stay on the edge (it may slope or bend); let go if it is gone.
                if (TryLedge(pos, up, into, in move, out float top, out Vector3 normal, out float distance))
                {
                    pos += (up * (top - move.HangHeight) + into * (distance - move.LedgeDistance)).ToDouble();
                    move.WallNormal = normal;
                    move.Velocity = left * move.ShimmyVelocity;
                }
                else
                {
                    move.Mode = MovementMode.Airborne;
                    move.Velocity = Vector3.Zero;
                    _ledgeCooldowns[entity] = LedgeCooldown;
                }
            }
        }
        else
        {
            // Pull-up: rise to the top, then over the lip (they overlap a little), then stand.
            float t = move.ClimbProgress;
            // The hands stay on the edge while the shoulders come up to it, so the rise is slow enough for the arms to
            // reach down to the edge (about shoulder height when the body starts over it).
            float rise = move.LedgeHeight * SmoothStep(t / 0.85f);
            float over = (move.LedgeDistance + BodyRadius + 0.1f) * SmoothStep((t - 0.35f) / 0.65f);
            pos += (up * (rise - move.ClimbRise) + into * (over - move.ClimbForward)).ToDouble();
            float dRise = rise - move.ClimbRise;
            move.ClimbRise = rise; move.ClimbForward = over;
            move.Velocity = up * (dRise / MathF.Max(dt, 1e-4f));
            if (t >= 1f)
            {
                move.Mode = MovementMode.Free;
                move.Grounded = true;
                move.Velocity = Vector3.Zero;
                // Up out of a crouch: the crouch spring stands the body the rest of the way.
                move.Crouch = 1f; move.CrouchVelocity = 0f; move.CrouchHold = 0.05f;
                _ledgeCooldowns[entity] = LedgeCooldown;
            }
        }

        if (move.Mode == MovementMode.Airborne) move.WallRunTime = 0f;
        transform.Position = pos;
        transform.Rotation = Orientation(up, move.Yaw);
        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            loco.MoveSpeed = 0f;
            loco.PendingTravel = 0f;
            loco.CycleLengthOverride = 0f;
            loco.Sneak = Math.Clamp(move.Crouch, 0f, 1f);
        }
    }

    private static float SmoothStep(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }

    // =========================================================================================================
    // Climbing
    // =========================================================================================================

    private readonly Dictionary<Entity, float> _climbCooldowns = new();
    private const float ClimbCooldown = 0.35f;

    /// <summary>
    /// Grabbing a wall: the block / climb button held facing a wall within arm's reach (the keys' way, else the facing).
    /// On the ground the keys must also push into it, so holding the button against a wall still blocks; in the air (a
    /// jump, a fall, a wall run) the hands catch it straight away.
    /// </summary>
    private bool TryStartClimb(Vector3D<double> pos, Vector3 up, Vector3 forward, Vector3 wish, in CombatMovementComponent move, out WorldHit wall)
    {
        wall = default;
        Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        var chest = pos + (up * ProbeHeight).ToDouble();
        if (!TryWall(chest, toward, out wall, BodyRadius + 0.45f)) return false;
        Vector3 n = wall.Normal;
        if (Vector3.Dot(toward, -n) < 0.5f) return false;
        if (move.Grounded && move.Mode != MovementMode.WallRun && Vector3.Dot(wish, -n) < 0.5f) return false;
        // Something to hold at head height too (not a knee-high block: that is a step or a mantle).
        var head = (pos + (up * 1.6f).ToDouble()).ToFloat();
        return Core.WorldQuery.RaycastWorld(head, -n, BodyRadius + 0.8f, out var top) && Vector3.Dot(top.Normal, n) > 0.7f;
    }

    /// <summary>
    /// Grip at an edge: a ledge (<see cref="TryLedge"/>) the way the keys push (else the facing; off a wall run, into the
    /// wall). On the ground the keys must push into the wall, so holding the button in front of a wall still blocks.
    /// </summary>
    private bool TryGripEdge(Vector3D<double> pos, Vector3 up, Vector3 forward, Vector3 wish, in CombatMovementComponent move,
                             out float top, out Vector3 normal, out float distance)
    {
        top = 0f; normal = Vector3.Zero; distance = 0f;
        Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        if (!TryLedge(pos, up, toward, in move, out top, out normal, out distance)) return false;
        if (Vector3.Dot(toward, -normal) < 0.5f) return false;
        if (move.Grounded && move.Mode != MovementMode.WallRun && Vector3.Dot(wish, -normal) < 0.5f) return false;
        return true;
    }

    private void StartClimb(ref CombatMovementComponent move, ref Vector3D<double> pos, Vector3 up, in WorldHit wall)
    {
        Vector3 n = wall.Normal - up * Vector3.Dot(wall.Normal, up);
        n = Vector3.Normalize(n);
        move.Mode = MovementMode.Climb;
        move.WallNormal = n;
        move.WallIsFront = true;
        move.Yaw = YawOf(up, -n);
        move.Grounded = false;
        move.Maneuver = Maneuver.None;
        move.Velocity = Vector3.Zero;
        move.ClimbVelocity = Vector2.Zero;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        move.Crouch = 0f; move.CrouchVelocity = 0f; move.LandingPending = 0f;
        move.WallRunTime = 0f;
        // Square to the face at the climbing distance (a step up off the floor, so the feet find the wall).
        var chest = (pos + (up * ProbeHeight).ToDouble()).ToFloat();
        float dist = Core.WorldQuery.RaycastWorld(chest, -n, 2f, out var square) ? square.Distance : move.ClimbDistance;
        pos += (-n * (dist - move.ClimbDistance) + up * 0.1f).ToDouble();
    }

    /// <summary>
    /// On the wall: W/S climb up and down, A/D along it, at <see cref="CombatMovementComponent.ClimbSpeed"/> (easing in
    /// and out). The body faces the face and is held off it; it follows the face round bends. Moving along stops where
    /// the wall ends; climbing up past its top pulls up over the edge (or hangs from it); climbing down onto the floor
    /// stands. Letting go of the button drops; Space kicks off the wall.
    /// </summary>
    private void StepClimb(Entity entity, ref CombatMovementComponent move, ref TransformComponent transform, Vector3D<double> pos, Vector3 up, in MovementIntent intent, float dt)
    {
        Vector3 n = move.WallNormal, into = -n;
        Vector3 right = Vector3.Normalize(Vector3.Cross(into, up));
        move.Yaw = YawOf(up, into);
        move.Grounded = false;
        move.Tilt = Vector2.Zero; move.TiltVelocity = Vector2.Zero;
        bool hasLoco = entity.Has<ProceduralLocomotionComponent>();

        void Leave(ref CombatMovementComponent m, Vector3 velocity)
        {
            m.Mode = MovementMode.Airborne;
            m.Velocity = velocity;
            m.ClimbVelocity = Vector2.Zero;
            _climbCooldowns[entity] = ClimbCooldown;
        }

        if (!intent.Grip) Leave(ref move, n * 0.8f);
        else if (intent.Jump) { Leave(ref move, n * (move.WallJumpOutSpeed * 0.7f) + up * (move.WallJumpUpSpeed * 0.8f)); move.Yaw = YawOf(up, n); }
        else
        {
            Vector2 want = new Vector2(intent.Move.X, intent.Move.Y);
            if (want.LengthSquared() > 1f) want = Vector2.Normalize(want);
            want *= move.ClimbSpeed;
            // Along the wall only while it goes on that way.
            if (MathF.Abs(want.X) > 1e-3f)
            {
                var side = pos + (up * ProbeHeight + right * (MathF.Sign(want.X) * 0.4f)).ToDouble();
                if (!TryWall(side, into, out var sideHit, move.ClimbDistance + 0.4f) || Vector3.Dot(sideHit.Normal, n) < 0.7f) want.X = 0f;
            }
            float accel = 6f * dt;
            move.ClimbVelocity = new Vector2(
                move.ClimbVelocity.X + Math.Clamp(want.X - move.ClimbVelocity.X, -accel, accel),
                move.ClimbVelocity.Y + Math.Clamp(want.Y - move.ClimbVelocity.Y, -accel, accel));
            Vector3 vel = right * move.ClimbVelocity.X + up * move.ClimbVelocity.Y;
            pos += (vel * dt).ToDouble();
            move.ClimbTravel += new Vector2(MathF.Abs(move.ClimbVelocity.X), MathF.Abs(move.ClimbVelocity.Y)) * dt;
            move.Velocity = vel;

            var chest = pos + (up * ProbeHeight).ToDouble();
            var head = (pos + (up * 1.6f).ToDouble()).ToFloat();
            bool wallAtHead = Core.WorldQuery.RaycastWorld(head, into, move.ClimbDistance + 0.6f, out var headHit) && Vector3.Dot(headHit.Normal, n) > 0.7f;
            if (!wallAtHead && move.ClimbVelocity.Y > 0f)
            {
                // The top: over the edge (a hang first when it is still high), else stop at it.
                if (TryLedge(pos, up, into, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist))
                {
                    GrabLedge(ref move, ref pos, up, top, ledgeNormal, ledgeDist, true);
                    if (move.Mode == MovementMode.LedgeHang) { move.Mode = MovementMode.LedgeClimb; move.LedgeTime = 0f; } // still climbing: straight over
                    _climbCooldowns[entity] = ClimbCooldown;
                }
                else
                {
                    pos -= (up * (move.ClimbVelocity.Y * dt)).ToDouble();
                    move.ClimbVelocity = move.ClimbVelocity with { Y = 0f };
                }
            }
            if (move.Mode == MovementMode.Climb)
            {
                if (TryWall(chest, into, out var face, move.ClimbDistance + 0.6f) && Vector3.Dot(face.Normal, n) > 0.5f)
                {
                    // Follow the face round bends, held at the climbing distance.
                    Vector3 fn = face.Normal - up * Vector3.Dot(face.Normal, up);
                    if (fn.LengthSquared() > 1e-4f) move.WallNormal = Vector3.Normalize(fn);
                    pos += (into * (face.Distance - move.ClimbDistance) * MathF.Min(1f, 12f * dt)).ToDouble();
                }
                else Leave(ref move, Vector3.Zero); // nothing to hold

                // Down onto the floor: stand.
                if (move.Mode == MovementMode.Climb && move.ClimbVelocity.Y < 0f
                    && Core.WorldQuery.RaycastWorld((pos + (up * 0.3f).ToDouble()).ToFloat(), -up, 0.35f, out var floor) && Vector3.Dot(floor.Normal, up) > 0.7f)
                {
                    pos += (up * (0.3f - floor.Distance)).ToDouble();
                    move.Mode = move.InFreeZone ? MovementMode.Free : MovementMode.Lane;
                    move.Grounded = true;
                    move.Velocity = Vector3.Zero;
                    move.ClimbVelocity = Vector2.Zero;
                    _climbCooldowns[entity] = ClimbCooldown;
                }
            }
        }

        transform.Position = pos;
        transform.Rotation = Orientation(up, move.Yaw);
        if (hasLoco)
        {
            ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
            loco.MoveSpeed = 0f;
            loco.PendingTravel = 0f;
            loco.CycleLengthOverride = 0f;
            loco.Sneak = 0f;
        }
    }

    /// <summary>
    /// A jump press next to a wall the body runs or pushes toward (the keys, else the facing), within ~70 degrees of
    /// head-on, fast enough. The speed into the wall counts what the keys ask for as well as the velocity: pressed up
    /// against a wall the collision has already taken the velocity into it away, and running straight up must still work.
    /// </summary>
    private bool TryWallRunStart(Vector3D<double> chest, Vector3 wish, Vector3 forward, Vector3 hVel, in MovementIntent intent,
                                 in CombatMovementComponent move, float speed, out WorldHit wall, out float into)
    {
        into = 0f;
        Vector3 seek = wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        float reach = BodyRadius + 0.9f; // a jump a step short of the wall still reaches it (measured square to the face)
        if (!TryWall(chest, seek, out wall, reach * 1.6f) && !TryWall(chest, forward, out wall, reach * 1.6f)) return false;
        if (wall.Distance * MathF.Max(Vector3.Dot(seek, -wall.Normal), Vector3.Dot(forward, -wall.Normal)) > reach) return false;
        Vector3 n = wall.Normal;
        float facing = MathF.Max(Vector3.Dot(seek, -n), Vector3.Dot(forward, -n));
        if (facing < 0.35f) return false;
        float push = Math.Clamp(intent.Move.Length(), 0f, 1f) * speed * MathF.Max(0f, Vector3.Dot(seek, -n));
        into = MathF.Max(MathF.Max(0f, Vector3.Dot(hVel, -n)), push);
        Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
        float approach = MathF.Max(hVel.Length(), push);
        if (approach < 1.5f) return false; // a walk counts: a jump while walking into a wall still scrambles up it
        // Glancing runs need some speed along the wall; head-on ones some speed into it.
        return into > 1.2f || tangent.Length() >= move.WallRunMinSpeed;
    }

    /// <summary>
    /// Starts a wall run. Speed into the wall turns into speed up it (<see cref="CombatMovementComponent.WallRunRedirect"/>);
    /// the speed along it is kept. Head-on goes straight up, a glancing run goes along it, anything between goes diagonally.
    /// </summary>
    private void StartWallRun(Entity entity, ref CombatMovementComponent move, Vector3 normal, float into, ref Vector3 hVel, ref float vUp)
    {
        move.Mode = MovementMode.WallRun;
        move.WallNormal = normal;
        move.WallRunTime = 0f;
        Vector3 tangent = hVel - normal * Vector3.Dot(hVel, normal);
        float upFromRun = MathF.Min(into * move.WallRunRedirect, move.WallClimbSpeed);
        vUp = MathF.Max(Math.Clamp(vUp, 1.0f, 4f), upFromRun); // at least a little lift, like a kick off the wall
        float along = tangent.Length();
        if (along > into && along > 0.5f && along < move.RunSpeed) tangent = tangent / along * move.RunSpeed; // a side run keeps its pace
        hVel = tangent;
        move.WallIsFront = false;
        UpdateWallDirection(ref move, tangent, vUp);
        _leftLane[entity] = !move.InFreeZone;
    }

    /// <summary>The run's direction in the wall plane: <see cref="CombatMovementComponent.WallVertical"/> and, past about
    /// 55 degrees up (with hysteresis), facing the wall.</summary>
    private static void UpdateWallDirection(ref CombatMovementComponent move, Vector3 tangent, float vUp)
    {
        float along = tangent.Length();
        float k = MathF.Atan2(MathF.Max(0f, vUp), along) / (MathF.PI * 0.5f);
        move.WallVertical = Math.Clamp(k, 0f, 1f);
        if (move.WallIsFront) move.WallIsFront = along < 2.5f; // stays facing the wall until it really runs sideways
        else move.WallIsFront = k > 0.6f && along < 2f;
    }

    private bool TryWall(Vector3D<double> chest, Vector3 dir, out WorldHit hit, float reach = 0f)
    {
        hit = default;
        if (dir.LengthSquared() < 1e-6f) return false;
        Vector3 d = Vector3.Normalize(dir);
        if (reach <= 0f) reach = BodyRadius + 0.45f;
        return Core.WorldQuery.RaycastWorld(chest.ToFloat(), d, reach, out hit) && MathF.Abs(hit.Normal.Y) < 0.7f;
    }

    /// <summary>Removes the part of the velocity that would push the body into a wall (knee, chest and head probes along
    /// the motion and to either side of it).</summary>
    private Vector3 CollideWalls(Vector3D<double> pos, Vector3 up, Vector3 hVel, float dt, float clearance)
    {
        float speed = hVel.Length();
        if (speed < 1e-4f) return hVel;
        Vector3 dir = hVel / speed;
        Vector3 side = Vector3.Cross(up, dir);
        float radius = MathF.Max(BodyRadius, clearance);
        foreach (float h in WallProbeHeights)
        {
            var origin = (pos + (up * h).ToDouble()).ToFloat();
            foreach (var probe in new[] { dir, Vector3.Normalize(dir + side), Vector3.Normalize(dir - side) })
            {
                float reach = radius + speed * dt + 0.05f;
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

    /// <summary>Heights of the wall probes above the feet: knees, hips, chest and shoulders.</summary>
    private static readonly float[] WallProbeHeights = { 0.35f, 0.75f, 1.1f, 1.45f };

    /// <summary>Probe directions for the push-out, round the body.</summary>
    private static readonly Vector3[] RingDirections = Enumerable.Range(0, 12)
        .Select(i => new Vector3(MathF.Sin(i * MathF.PI / 6f), 0f, MathF.Cos(i * MathF.PI / 6f))).ToArray();

    /// <summary>
    /// Pushes the body back out of any wall closer than <paramref name="clearance"/> (rays round the body at the probe
    /// heights; the deepest push per face wins), and takes the velocity into the wall away. Whatever got the body there (a
    /// corner, a sideways slide, a roll, the facing turning the arms into it), it ends every step clear of the wall.
    /// </summary>
    private Vector3D<double> Depenetrate(Vector3D<double> pos, Vector3 up, float clearance, ref Vector3 hVel)
    {
        if (clearance <= 0f) return pos;
        Quaternion toUp = global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up);
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 push = Vector3.Zero;
            foreach (float h in WallProbeHeights)
            {
                var origin = (pos + (up * h).ToDouble()).ToFloat();
                foreach (var ring in RingDirections)
                {
                    Vector3 probe = Vector3.Transform(ring, toUp);
                    if (!Core.WorldQuery.RaycastWorld(origin, probe, clearance + 0.02f, out var hit)) continue;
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

    private Vector3 UpAt(Vector3D<double> pos)
    {
        double best = double.MaxValue;
        Vector3 up = Vector3.UnitY;
        foreach (var (center, _) in _planetList)
        {
            var d = pos - center;
            double l = d.LengthSquared;
            if (l >= best || l < 1e-6) continue;
            best = l;
            up = Vector3.Normalize(d.ToFloat());
        }
        return up;
    }

    /// <summary>Rotation taking +Y to <paramref name="up"/>, then yawing about it.</summary>
    public static Quaternion Orientation(Vector3 up, float yaw)
    {
        Quaternion align = global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), align));
    }

    public static Vector3 Forward(Vector3 up, float yaw) => Vector3.Transform(Vector3.UnitZ, Orientation(up, yaw));

    /// <summary>Yaw (about <paramref name="up"/>) whose forward is <paramref name="direction"/> projected on the ground plane.</summary>
    public static float YawOf(Vector3 up, Vector3 direction)
    {
        Quaternion inv = Quaternion.Inverse(global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up));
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

    /// <summary>
    /// Overgrowth movement: the keys are an acceleration and nothing more. The velocity accelerates toward the pushed
    /// direction at the walk or run speed (<see cref="Rate"/>: brisk on the ground, a quarter of it in the air); the facing and
    /// the tilt are reactions to the velocity that results (<see cref="StepFacingAndTilt"/>), never inputs, so the animation
    /// can't make the controls lag.
    /// </summary>
    private static void OvergrowthFree(ref CombatMovementComponent move, in MovementIntent intent, Vector3 wish, Vector3 up, float speed, float dt, ref Vector3 hVel)
    {
        move.TurningInPlace = false;
        float mag = Math.Clamp(intent.Move.Length(), 0f, 1f);
        Vector3 target = wish * (mag * speed);
        hVel = LaneMath.MoveTowards(hVel, target, Rate(move, hVel.Length(), target.Length()) * dt);
    }

    /// <summary>
    /// The body's reactions to its own motion. With <see cref="CombatMovementComponent.VelocityFacing"/> it turns toward
    /// the way it is <em>actually</em> going (sliding along a wall, along the wall), at <see cref="CombatMovementComponent.FacingTurnRate"/>.
    /// Every character tilts into its horizontal acceleration like a skater keeping its centre of mass over its feet: a
    /// spring toward <see cref="CombatMovementComponent.TiltPerAcceleration"/> x the acceleration in the body's frame, up to
    /// <see cref="CombatMovementComponent.MaxTilt"/>. Rolls and flips own the body's rotation, so the tilt springs back to 0.
    /// </summary>
    public static void StepFacingAndTilt(ref CombatMovementComponent move, Vector3 hVel, Vector3 up, float dt)
    {
        const float deg = MathF.PI / 180f;
        float groundSpeed = hVel.Length();
        bool free = move.Maneuver == Maneuver.None && move.Mode != MovementMode.WallRun;
        if (move.VelocityFacing && free && !move.HoldFacing && !move.SquaredUp && groundSpeed > move.FacingMinSpeed)
        {
            float delta = LaneMath.WrapAngle(YawOf(up, hVel) - move.Yaw);
            float stepMax = move.FacingTurnRate * deg * dt;
            move.Yaw += Math.Clamp(delta, -stepMax, stepMax);
        }

        Vector3 accel = dt > 1e-5f ? (hVel - move.LastGroundVelocity) / dt : Vector3.Zero;
        move.LastGroundVelocity = hVel;
        Vector3 forward = Forward(up, move.Yaw);
        Vector3 left = -Vector3.Normalize(Vector3.Cross(forward, up)); // +X of the body is its left
        Vector2 want = Vector2.Zero;
        // In a fight the body does not lean into its moves: the fighters spend their energy on the fight, and a lean would upset the leap.
        if (free && move.Grounded && !move.InCombat)
        {
            want = new Vector2(Vector3.Dot(accel, forward), Vector3.Dot(accel, left)) * move.TiltPerAcceleration;
            float len = want.Length();
            if (len > move.MaxTilt && len > 1e-5f) want *= move.MaxTilt / len;
            want += move.LeanOffset + move.BalanceLean;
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
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(targetYaw - move.Yaw), -move.MoveTurnRate * deg * dt, move.MoveTurnRate * deg * dt);
        hVel = LaneMath.MoveTowards(hVel, dir * mag * spd, Rate(move, hVel.Length(), mag * spd) * dt);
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

    /// <summary>The lane track frame nearest a position (cameras and aim), with the track's origin.</summary>
    public bool TryGetTrackFrame(Vector3D<double> pos, out TrackFrame frame, out Vector3D<double> origin)
    {
        int track = NearestTrack(pos);
        frame = default; origin = default;
        if (track < 0) return false;
        frame = TrackFrame.From(_trackList[track].Rotation, _trackList[track].Track);
        origin = _trackList[track].Origin;
        return true;
    }

    private int NearestTrack(Vector3D<double> pos)
    {
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _trackList.Count; i++)
        {
            var frame = TrackFrame.From(_trackList[i].Rotation, _trackList[i].Track);
            var rel = (pos - _trackList[i].Origin).ToFloat();
            var (along, across) = frame.Project(rel);
            float height = Vector3.Dot(rel, frame.Up);
            // A local zone: the lanes plus a small margin, over the track's length (plus the Arena-end run-off).
            float halfWidth = frame.Track.LaneCount * frame.Track.LaneWidth * 0.5f + LaneCaptureMargin;
            if (frame.Track.HalfLength > 0f && MathF.Abs(along) > frame.Track.HalfLength + 2f) continue;
            if (MathF.Abs(height) > 6f) continue;
            if (MathF.Abs(across) > halfWidth) continue;
            double d = MathF.Abs(across) + MathF.Abs(height) * 0.1f;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    /// <summary>
    /// Free characters near a lane zone are drawn onto it: a sideways velocity towards the nearest track, strongest at the
    /// capture line and fading out over <see cref="LanePullRange"/>, unless the character is already moving away from it.
    /// </summary>
    private Vector3 LanePull(Vector3D<double> pos, Vector3 hVel)
    {
        Vector3 best = Vector3.Zero;
        float bestStrength = 0f;
        for (int i = 0; i < _trackList.Count; i++)
        {
            var frame = TrackFrame.From(_trackList[i].Rotation, _trackList[i].Track);
            var rel = (pos - _trackList[i].Origin).ToFloat();
            var (along, across) = frame.Project(rel);
            if (frame.Track.HalfLength > 0f && MathF.Abs(along) > frame.Track.HalfLength) continue;
            if (MathF.Abs(Vector3.Dot(rel, frame.Up)) > 2f) continue;
            float edge = frame.Track.LaneCount * frame.Track.LaneWidth * 0.5f + LaneCaptureMargin;
            float outside = MathF.Abs(across) - edge;
            if (outside <= 0f || outside >= LanePullRange) continue;
            Vector3 toward = -frame.Across * MathF.Sign(across);
            if (Vector3.Dot(hVel, -toward) > 0.5f) continue; // walking away: let it go
            float strength = 1f - outside / LanePullRange;
            if (strength > bestStrength) { bestStrength = strength; best = toward * (LanePullSpeed * strength); }
        }
        return best;
    }

    /// <summary>
    /// Arena ends: past the end of a track whose end resolves to <see cref="LaneEndMode.Arena"/>, the character is released
    /// into free movement; it returns to lane mode once it is <see cref="LaneMath.ArenaReturnMargin"/> back inside the track
    /// (the gap stops it flickering between modes at the line). Off every track the last state holds.
    /// </summary>
    private bool UpdateArenaRelease(Entity entity, Vector3D<double> pos, int trackIndex)
    {
        bool released = _arenaRelease.GetValueOrDefault(entity);
        if (trackIndex < 0) return released;
        var track = _trackList[trackIndex].Track;
        if (track.HalfLength <= 0f) { _arenaRelease.Remove(entity); return false; }
        var frame = TrackFrame.From(_trackList[trackIndex].Rotation, track);
        float along = Vector3.Dot((pos - _trackList[trackIndex].Origin).ToFloat(), frame.Along);
        var ends = _trackEnds[trackIndex];
        var end = along < 0f ? ends.Min : ends.Max;
        if (MathF.Abs(along) > track.HalfLength) released = end == LaneEndMode.Arena;
        else if (MathF.Abs(along) < track.HalfLength - LaneMath.ArenaReturnMargin) released = false;
        _arenaRelease[entity] = released;
        return released;
    }

    /// <summary>True while the character is in free movement because it walked off an Arena end of a track.</summary>
    public bool IsReleasedToArena(Entity entity) => _arenaRelease.GetValueOrDefault(entity);

    /// <summary>The resolved end behaviour (-X end, +X end) of the track nearest <paramref name="pos"/>.</summary>
    public bool TryGetTrackEnds(Vector3D<double> pos, out LaneEndMode min, out LaneEndMode max)
    {
        int track = NearestTrack(pos);
        min = max = LaneEndMode.Block;
        if (track < 0 || track >= _trackEnds.Count) return false;
        (min, max) = _trackEnds[track];
        return true;
    }

    private bool InZone(Vector3D<double> pos)
    {
        foreach (var (center, rotation, half) in _zoneList)
            if (LaneMath.InsideZone((pos - center).ToFloat() + new Vector3(0f, 0.01f, 0f), rotation, half)) return true;
        return false;
    }

    /// <summary>Lane centre (world) of a lane on the track nearest <paramref name="pos"/> (AI and tests).</summary>
    public bool TryGetLanePosition(Vector3D<double> pos, int lane, out Vector3D<double> lanePos)
    {
        lanePos = pos;
        int track = NearestTrack(pos);
        if (track < 0) return false;
        var frame = TrackFrame.From(_trackList[track].Rotation, _trackList[track].Track);
        var rel = (pos - _trackList[track].Origin).ToFloat();
        var (along, _) = frame.Project(rel);
        lanePos = _trackList[track].Origin + (frame.Along * along + frame.Across * frame.LaneOffset(frame.ClampLane(lane)) + frame.Up * Vector3.Dot(rel, frame.Up)).ToDouble();
        return true;
    }
}
