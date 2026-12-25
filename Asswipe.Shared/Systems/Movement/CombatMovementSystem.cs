using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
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

    /// <summary>Marks the character as having left its lane (a jump rides off it) or not.</summary>
    public void SetLeftLane(Entity e, bool left) => _leftLane[e] = left;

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
    /// <summary>Down, the quick get-up waits for a fresh press: keys still held from before the fall must be let go first.</summary>
    private readonly Dictionary<Entity, bool> _getUpArmed = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.05f);
        if (dt <= 0f) return;

        _lanes.Refresh();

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
            // Whoever sits stays there: the other one gives way.
            bool ours = (Core.IsServer || !e.Has<NetworkIdComponent>() || e.Has<PredictedLocallyComponent>()) && e.Get<CombatMovementComponent>().Mode != MovementMode.Sit;
            _bumpers.Add((e, pos, UpOf(e), MathF.Max(1f, e.Get<CombatMovementComponent>().Mass), ours));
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
        if (!entity.Has<BodyUpComponent>()) AddComponent(entity, new BodyUpComponent());
        ref var move = ref entity.Get<CombatMovementComponent>();
        ref var transform = ref entity.Get<TransformComponent>();
        if (_sitting.Sit(entity, ref move, ref transform, dt))
        {
            if (entity.Has<ProceduralLocomotionComponent>()) entity.Get<ProceduralLocomotionComponent>().MoveSpeed = 0f;
            _rollWasHeld[entity] = move.Intent.Roll;
            return;
        }
        Vector3 drifted = entity.Get<BodyUpComponent>().Drift;
        Vector3 up = _gravity.Stand(entity, ref move, ref transform, dt);
        Vector3D<double> pos = transform.Position;

        if (!move.Initialized) Initialize(entity, ref move, transform, up);

        move.HasGroundPush = false;
        move.GroundPush = Vector3.Zero;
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
        if (_swimming.Step(entity, ref move, ref transform, up, dt) || _floating.Step(entity, ref move, ref transform, dt))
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
        // Getting up off the floor: the keys wait until the body is up in the crouch.
        if (move.GetUpKind != GetUpKind.None)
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
            _ledges.StepLedge(entity, ref move, ref transform, pos, up, wish, intent, dt);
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
                MovementManeuvers.StartRoll(ref move, Vector3.Normalize(dir), MathF.Max(hVel.Length(), move.RollMinSpeed + 1f), forward, right, fromCrouch: false);
                move.PendingRoll = false;
                move.GetUpMove = Vector2.Zero;
            }
            else if (runRoll)
            {
                // Ctrl while running: roll the way the keys push (any angle to the body: the pose mixes the front and side
                // tucks by it), or the way the body is going with nothing held.
                Vector3 dir = wish.LengthSquared() > 0.01f ? wish : Vector3.Normalize(hVel);
                MovementManeuvers.StartRoll(ref move, dir, hVel.Length(), forward, right, fromCrouch: false);
            }
        }

        // Space with a side key in a fight: the leap, a quick hop to that side (the player's own move, any time).
        if (canAct && move.Grounded && move.InCombat && intent.Jump && MathF.Abs(intent.Move.X) > 0.5f)
        {
            Vector3 side = free ? right : frame.Across;
            MovementManeuvers.StartManeuver(ref move, Maneuver.Leap, side * MathF.Sign(intent.Move.X), move.LeapDistance, move.LeapTime);
            // A hop off the ground (LeapHeight up, at the body's gravity). It can get out of a blow's way, but the body is
            // not invulnerable while it does: no evade frames.
            float hop = MathF.Sqrt(2f * MathF.Max(0f, move.Gravity * move.Weight) * move.LeapHeight);
            MovementManeuvers.AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * hop));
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
            MovementManeuvers.StartRoll(ref move, dir, hVel.Length(), forward, right, fromCrouch: false);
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
            move.RollAngle = 360f * MovementManeuvers.FlipCurve(move.RollPhase, move.FlipAnticipation);
            /* No steering from the keys mid air roll (it keeps the flight it set off with).
            hVel += wish * Math.Clamp(intent.Move.Length(), 0f, 1f) * move.FlipAirControl * dt;
            */
            if (move.RollPhase >= 1f) { move.RollAngle = 360f; MovementManeuvers.EndManeuver(ref move); move.DashCooldownLeft = 0f; }
        }
        else if (move.Maneuver == Maneuver.Roll)
        {
            // Ground roll: one turn at its speed (bleeding off toward the slowest roll), the way it set off; no steering.
            // Out of the roll: ease toward the speed the keys ask for (a sneak with Ctrl held, a stop with nothing held).
            float exit = intent.Roll ? MathF.Min(speed, move.WalkSpeed * 0.35f) : speed * Math.Clamp(intent.Move.Length(), 0f, 1f);
            float rollSpeed = MovementManeuvers.StepRoll(ref move, intent, exit, dt);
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
            hVel = move.ManeuverDirection * MovementManeuvers.LeapSpeed(move.LeapDistance, move.LeapTime, move.ManeuverTime);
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
                _wallRuns.EndRun(entity, n);
                _leftLane[entity] = !free; // ride the jump off the lane; land back on the nearest lane
            }
            else if (move.Maneuver != Maneuver.AirFlip && _wallRuns.TryWallRunStart(entity, chest, wish, forward, hVel, intent, in move, speed, out var runWall, out float into) && !_wallRuns.Spent(entity, runWall.Normal))
            {
                // A jump at a wall the body runs (or presses) toward: run on it, up it as much as the run came at it head-on.
                if (move.Grounded) vUp = MathF.Max(vUp, move.JumpSpeed * 0.75f); // the jump's own kick: even a walk scrambles a body-height up
                move.Grounded = false;
                _wallRuns.StartWallRun(entity, ref move, runWall.Normal, into, ref hVel, ref vUp);
            }
            else if (move.Grounded)
            {
                // An impulse: the take-off adds to the velocity (a jump off something rising goes higher).
                MovementManeuvers.AddImpulse(in move, ref hVel, ref vUp, up, up * (move.Mass * move.JumpSpeed));
                move.Grounded = false;
                move.Mode = MovementMode.Airborne;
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

        // Mid air roll a wall is not run on: it is hit (a crash, below).
        if (move.Mode == MovementMode.Airborne && move.Maneuver != Maneuver.AirFlip && !_wallRuns.OnCooldown(entity) && hVel.Length() >= move.WallRunMinSpeed)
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

        // Ledge grab: in the air (or running up a wall head-on), facing a wall whose top is within the hands' reach, with
        // the grip (right mouse) held: nothing is grabbed by itself.
        if (move.LedgeGrab && intent.Grip && move.Maneuver == Maneuver.None && !_ledges.OnCooldown(entity)
            && (move.Mode == MovementMode.Airborne || (move.Mode == MovementMode.WallRun && move.WallIsFront)) && !move.Grounded)
        {
            Vector3 toward = move.Mode == MovementMode.WallRun ? -move.WallNormal : forward;
            if (Vector3.Dot(hVel, toward) > -0.5f && _ledges.TryLedge(entity, pos, up, toward, in move, out float top, out Vector3 ledgeNormal, out float ledgeDist)
                && (top >= move.HangHeight - 0.35f || LedgeMovementSystem.PushesUp(intent, wish, -ledgeNormal)))
            {
                _ledges.GrabLedge(entity, ref move, ref pos, up, top, ledgeNormal, ledgeDist, LedgeMovementSystem.PushesUp(intent, wish, -ledgeNormal));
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
            bool stillOnWall = TryWall(chest, -n, up, out var wall, BodyRadius + 0.9f) && Vector3.Dot(wall.Normal, n) > 0.8f;
            Vector3 tangent = hVel - n * Vector3.Dot(hVel, n);
            Vector3 tangentBefore = tangent;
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

        if (move.Mode != MovementMode.WallRun)
        {
            Vector3 before = hVel;
            hVel = CollideWalls(pos, up, hVel, dt, move.WallClearance);
            // Pushing into a wall that stops the body is not a push it can lean into.
            Vector3 stopped = before - hVel;
            if (move.HasGroundPush && stopped.LengthSquared() > 1e-8f)
            {
                Vector3 into = Vector3.Normalize(stopped);
                move.GroundPush -= into * MathF.Max(0f, Vector3.Dot(move.GroundPush, into));
            }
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
        Vector3 pull = free && !move.VelocityFacing && move.Grounded && move.Maneuver == Maneuver.None && !_sideExit.Contains(entity) ? _lanes.LanePull(pos, hVel) : Vector3.Zero;
        // The wind makes the feet slip. Magnetic boots don't.
        if (move.Grounded && _wind.Field.Any && !entity.Get<BodyUpComponent>().Held)
            pull += Upright.Level(_wind.Field.PushAt(pos + (up * _gravity.Rules.CenterHeight).ToDouble(), hVel), up) * _wind.Rules.Slip;
        // So does the air that an open car or ship drives through.
        if (move.Grounded && !entity.Get<BodyUpComponent>().Held)
            pull += Upright.Level(_stream.PushAt(pos + (up * _gravity.Rules.CenterHeight).ToDouble(), hVel), up) * _wind.Rules.Slip;
        pos += ((hVel + pull) * dt + up * (vUp * dt)).ToDouble();
        if (move.Mode != MovementMode.WallRun) pos = Depenetrate(pos, up, move.WallClearance, ref hVel);

        // Ground.
        bool wasGrounded = move.Grounded;
        float fallSpeed = MathF.Max(0f, -vUp);
        float probeStart = move.StepHeight + 0.5f;
        var probeOrigin = pos + (up * probeStart).ToDouble();
        Vector3 groundNormal = up;
        if (Core.WorldQuery.RaycastWorld(probeOrigin, -up, probeStart + GroundSearch, out var ground))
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
        else
        {
            // Off the edge of the world: keep falling (FallSystem turns a long fall into a flailing ragdoll).
            move.Grounded = false;
        }
        move.FallTime = !move.Grounded && vUp < -1f ? move.FallTime + dt : move.Grounded ? 0f : move.FallTime;
        if (move.Grounded) { _wallRuns.ClearSpent(entity); move.HoldFacing = false; }
        if (move.Mode is MovementMode.WallRun or MovementMode.LedgeHang or MovementMode.LedgeClimb or MovementMode.Climb) move.HoldFacing = false;

        if (move.Grounded && !wasGrounded && move.Maneuver == Maneuver.AirFlip && move.AirRollLandingCrashes && !move.FlipFromRoll
            && move.RollAngle < 358f && move.CrashSpeed > 0f)
        {
            // An air roll into the ground: the body hits it as a ragdoll would (FallSystem takes the impact and ragdolls it),
            // sliding on with most of its flight and thrown back up by a hard landing.
            move.Crashed = true;
            move.CrashNormal = groundNormal;
            move.CrashImpactVelocity = hVel - up * fallSpeed;
            move.CrashVelocity = hVel * 0.7f + groundNormal * SurfaceRebound.Speed(-Vector3.Dot(move.CrashImpactVelocity, groundNormal));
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
                MovementManeuvers.StartRoll(ref move, move.ManeuverDirection, MathF.Max(hVel.Length(), move.RollMinSpeed), forward, right, fromCrouch: false);
                move.RollPhase = MovementManeuvers.InverseRollCurve(angle / 360f, move.RollEase);
                move.RollAngle = angle;
            }
            else MovementManeuvers.EndManeuver(ref move);
        }
        if (move.Grounded && !wasGrounded)
        {
            // Landing: the knees take it through the crouch spring, then spring back up. A plain 1D spring: the landing
            // adds velocity to it (toward crouched) in proportion to the speed it came down at, and the spring does the rest.
            move.CrouchVelocity += fallSpeed * move.LandingCompression;
        }
        MovementManeuvers.StepManeuver(ref move, dt);
        MovementManeuvers.StepCrouch(ref move, intent, dt);

        if (move.Grounded)
        {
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
        else if (intent.FaceLook && move.Maneuver == Maneuver.None && entity.Has<AimComponent>())
        {
            move.Yaw += Math.Clamp(LaneMath.WrapAngle(entity.Get<AimComponent>().Yaw - move.Yaw), -10f * dt, 10f * dt);
            move.TurningInPlace = false;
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

    /// <summary>Removes the part of the velocity that would push the body into a wall (knee, chest and head probes along
    /// the motion and to either side of it).</summary>
    private Vector3 CollideWalls(Vector3D<double> pos, Vector3 up, Vector3 hVel, float dt, float clearance)
    {
        float speed = hVel.Length();
        if (speed < 1e-4f) return hVel;
        Vector3 dir = hVel / speed;
        Vector3 side = Vector3.Cross(up, dir);
        float radius = MathF.Max(BodyRadius, clearance);
        ReadOnlySpan<Vector3> probes = [dir, Vector3.Normalize(dir + side), Vector3.Normalize(dir - side)];
        foreach (float h in WallProbeHeights)
        {
            var origin = pos + (up * h).ToDouble();
            foreach (var probe in probes)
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
        Quaternion toUp = Upright.Tilt(up);
        for (int pass = 0; pass < 2; pass++)
        {
            Vector3 push = Vector3.Zero;
            foreach (float h in WallProbeHeights)
            {
                var origin = pos + (up * h).ToDouble();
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
    /// Overgrowth movement: the keys ask for a push of the feet toward the pushed direction at the walk or run speed. In a
    /// fight and in the air it applies at once (<see cref="Rate"/>). Otherwise the body tips into it first: a share
    /// (<see cref="CombatMovementComponent.InstantPush"/>) starts at once and the rest grows as the lean comes up to the one
    /// that push needs. The facing and the lean are reactions (<see cref="StepFacingAndTilt"/>), never inputs.
    /// </summary>
    public static void OvergrowthFree(ref CombatMovementComponent move, in MovementIntent intent, Vector3 wish, Vector3 up, float speed, float dt, ref Vector3 hVel)
    {
        move.TurningInPlace = false;
        float mag = Math.Clamp(intent.Move.Length(), 0f, 1f);
        Vector3 target = wish * (mag * speed);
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
    public static void StepFacingAndTilt(ref CombatMovementComponent move, Vector3 hVel, Vector3 up, float dt)
    {
        const float deg = MathF.PI / 180f;
        float groundSpeed = hVel.Length();
        bool upright = move.Maneuver == Maneuver.None;
        bool onWall = move.Mode == MovementMode.WallRun;
        bool fight = move.InCombat || move.SquaredUp;
        if (move.VelocityFacing && upright && !onWall && !move.HoldFacing && !move.SquaredUp && !move.Intent.FaceLook)
        {
            Vector3 toward = groundSpeed > move.FacingMinSpeed ? hVel : move.GroundPush;
            if (toward.LengthSquared() > 1e-4f)
            {
                float rate = move.FacingTurnRate * deg;
                if (!fight && move.Grounded && move.PushAccel > 0f)
                    rate = MathF.Min(rate, MathF.Min(move.PushAccel, GripLimit(move)) / MathF.Max(1f, groundSpeed));
                float delta = LaneMath.WrapAngle(YawOf(up, toward) - move.Yaw);
                move.Yaw += Math.Clamp(delta, -rate * dt, rate * dt);
            }
        }

        Vector3 accel = dt > 1e-5f ? (hVel - move.LastGroundVelocity) / dt : Vector3.Zero;
        if (move.HasGroundPush) accel = move.GroundPush;
        move.LastGroundVelocity = hVel;
        Vector3 forward = Forward(up, move.Yaw);
        Vector3 left = -Vector3.Normalize(Vector3.Cross(forward, up)); // +X of the body is its left
        Vector2 want = Vector2.Zero;
        // In a fight the body does not lean into its moves: the fighters spend their energy on the fight, and a lean would upset the leap.
        if (upright && (move.Grounded || onWall) && !move.InCombat)
        {
            if (!move.SquaredUp)
            {
                var push = new Vector2(Vector3.Dot(accel, forward), Vector3.Dot(accel, left));
                float size = push.Length();
                if (size > 1e-4f) want = push / size * MathF.Min(move.MaxTilt, MathF.Atan(size / GravityOf(move)) / deg);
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

}
