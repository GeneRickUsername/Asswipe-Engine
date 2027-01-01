using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>
/// Deliberate 4-point Scramble, Pole/Truss, Cockpit-Rim, Chimneying, and Ladder traversal system.
/// <list type="bullet">
/// <item><b>Feature-Only Holds</b>: Rejects smooth sheer flat walls — only grabs real graspable geometry:
/// ladders, thin poles/truss struts (open air beside the bar), rims/ledges/cockpit lips (open air above),
/// flat/angled rungs, or opposing chimney walls (&lt; 1.35m apart).</item>
/// <item><b>1-Limb-at-a-Time Stepping</b>: Three limbs stay firmly planted on their 3D world holds while one
/// limb arcs smoothly to the next hold (<see cref="ScrambleHold.StepProgress"/>), driving full 4-limb IK.</item>
/// <item><b>Zero Oscillation / Zero Phasing</b>: No wall-normal teleport snap; multi-height swept collision
/// from the current position + floor-checked slips prevent wall phasing and falling through the world.</item>
/// </list>
/// </summary>
public sealed class ScrambleMovementSystem : EntitySystem
{
    [Dependency] private ClimbMovementSystem _climbs = default!;
    [Dependency] private WindSystem _wind = default!;
    [Dependency] private AirstreamSystem _stream = default!;

    private static readonly QueryDescription LaddersQuery = new QueryDescription().WithAll<LadderComponent, TransformComponent>();
    private readonly List<(Entity Entity, Vector3D<double> Bot, Vector3D<double> Top, Vector3 Normal)> _cachedLadders = new();

    /// <summary>Caches all ladders once per frame so 300 moving characters don't each run a full ECS query.</summary>
    public void RefreshLadders()
    {
        _cachedLadders.Clear();
        Core.World.Query(in LaddersQuery, (Entity e, ref LadderComponent lad, ref TransformComponent t) =>
        {
            Vector3D<double> bot = t.Position + Vector3.Transform(lad.LocalBottom, t.Rotation).ToDouble();
            Vector3D<double> top = t.Position + Vector3.Transform(lad.LocalTop, t.Rotation).ToDouble();
            if ((top - bot).LengthSquared < 1e-4) return;
            Vector3 norm = Vector3.Transform(lad.Facing, t.Rotation);
            norm = norm.LengthSquared() > 1e-6f ? Vector3.Normalize(norm) : Vector3.UnitZ;
            _cachedLadders.Add((e, bot, top, norm));
        });
    }

    public const float ScrambleTorsoRadius = 0.34f;
    public const float LimbReach = 0.90f;
    public const float StepTriggerStretch = 0.34f;
    public const float MaxHoldStretch = 1.05f;
    public const float BaseScrambleSpeed = 0.90f;
    public const float StepDuration = 0.22f;
    public const float SkillCheckInterval = 1.6f;

    /// <summary>Minimum lateral distance from the spine centerline (m) each limb must keep on its own side.</summary>
    public const float MinCenterlineGap = 0.06f;
    /// <summary>Minimum lateral separation (m) between left and right hands (or left and right feet) so limbs never cross.</summary>
    public const float MinPairSeparation = 0.14f;
    /// <summary>Minimum vertical clearance (m) hands must maintain above their ipsilateral feet.</summary>
    public const float MinHandAboveFoot = 0.28f;

    /// <summary>
    /// Validates that a candidate 3D hold respects human climbing anatomy: ipsilateral half-space (left limbs stay left of
    /// torso centerline and left of right limbs; right limbs stay right), vertical ordering (hands above feet), and staying
    /// in front of the climber's torso plane (unless chimney-braced between opposing walls).
    /// </summary>
    public static bool IsValidLimbHold(
        int limbIndex,
        Vector3D<double> candidate,
        Vector3D<double> torso,
        Vector3 up,
        Vector3 into,
        Vector3 right,
        in ScrambleStateComponent state,
        bool chimneyBraced = false)
    {
        Vector3 rel = (candidate - torso).ToFloat();
        if (!float.IsFinite(rel.X + rel.Y + rel.Z)) return false;

        float lat = Vector3.Dot(rel, right); // < 0 = character left, > 0 = character right
        float vert = Vector3.Dot(rel, up);
        float fwd = Vector3.Dot(rel, into);

        bool isLeft = limbIndex == 0 || limbIndex == 2;
        bool isHand = limbIndex == 0 || limbIndex == 1;

        // 1. Strict ipsilateral half-space & comfortable shoulder/hip lateral span
        if (isLeft)
        {
            if (lat > -MinCenterlineGap || lat < -0.78f) return false;
        }
        else
        {
            if (lat < MinCenterlineGap || lat > 0.78f) return false;
        }

        // 2. Never cross over the contralateral partner (HandL stays strictly left of HandR; FootL left of FootR)
        ScrambleHold partner = limbIndex switch
        {
            0 => state.HandR,
            1 => state.HandL,
            2 => state.FootR,
            _ => state.FootL
        };
        if (partner.Valid)
        {
            float partnerLat = Vector3.Dot((partner.WorldPoint - torso).ToFloat(), right);
            if (isLeft && lat > partnerLat - MinPairSeparation) return false;
            if (!isLeft && lat < partnerLat + MinPairSeparation) return false;
        }

        // 3. Vertical anatomical bounds + hands strictly above their ipsilateral feet
        if (isHand)
        {
            if (vert < -0.05f || vert > 0.85f) return false;
            ScrambleHold sameFoot = isLeft ? state.FootL : state.FootR;
            if (sameFoot.Valid)
            {
                float footVert = Vector3.Dot((sameFoot.WorldPoint - torso).ToFloat(), up);
                if (vert < footVert + MinHandAboveFoot) return false;
            }
        }
        else
        {
            if (vert < -0.95f || vert > 0.14f) return false;
            ScrambleHold sameHand = isLeft ? state.HandL : state.HandR;
            if (sameHand.Valid)
            {
                float handVert = Vector3.Dot((sameHand.WorldPoint - torso).ToFloat(), up);
                if (vert > handVert - MinHandAboveFoot) return false;
            }
        }

        // 4. Forward plane guard (don't twist arm/leg behind the spine unless bracing opposing chimney walls)
        if (!chimneyBraced && (fwd < -0.08f || fwd > 0.92f)) return false;

        return true;
    }

    /// <summary>
    /// Computes the ideal shoulder/hip probe socket for a limb while clamping lateral movement lead so moving sideways
    /// never pulls a left limb onto the right side of the chest (or vice versa).
    /// </summary>
    public static Vector3D<double> ComputeIdealSocket(int limbIndex, Vector3D<double> torso, Vector3 up, Vector3 right, Vector3 move3D)
    {
        bool isLeft = limbIndex == 0 || limbIndex == 2;
        bool isHand = limbIndex == 0 || limbIndex == 1;
        float baseLat = (isHand ? 0.28f : 0.22f) * (isLeft ? -1f : 1f);
        float baseVert = isHand ? 0.36f : -0.44f;

        Vector3 lead = move3D.LengthSquared() > 0.01f ? Vector3.Normalize(move3D) * 0.22f : Vector3.Zero;
        float leadLat = Vector3.Dot(lead, right);
        float leadVert = Vector3.Dot(lead, up);

        float targetLat = baseLat + leadLat;
        targetLat = isLeft ? Math.Clamp(targetLat, -0.52f, -0.14f) : Math.Clamp(targetLat, 0.14f, 0.52f);
        float targetVert = isHand
            ? Math.Clamp(baseVert + leadVert, 0.12f, 0.68f)
            : Math.Clamp(baseVert + leadVert, -0.74f, -0.18f);

        return torso + (up * targetVert + right * targetLat).ToDouble();
    }

    public bool TryAutoEngage(
        Entity entity,
        ref CombatMovementComponent move,
        Vector3D<double> pos,
        Vector3 up,
        Vector3 forward,
        Vector3 wish,
        bool blockedByWall,
        out ScrambleStateComponent state)
    {
        state = entity.Has<ScrambleStateComponent>() ? entity.Get<ScrambleStateComponent>() : new ScrambleStateComponent();
        if (state.ReengageCooldown > 0f) return false;
        if (OxygenOf(entity) <= 0.25f) return false;
        if (wish.LengthSquared() < 0.04f) return false;
        // Never hijack an upward jump into Scramble!
        if (Vector3.Dot(move.Velocity, up) > 0.45f) return false;

        // 1. Check nearby LadderComponent first (guaranteed high-reliability holds)
        if (TryFindLadder(pos + (up * 0.85f).ToDouble(), forward, out Entity ladder, out Vector3D<double> ladderPoint, out Vector3 ladderNormal))
        {
            Vector3 flatN = FlattenNormal(ladderNormal, up, -forward);
            Vector3 ladRight = SafeCross(-flatN, up, Vector3.UnitX);
            state.ActiveLadder = ladder;
            state.ActiveStepLimb = -1;
            state.ChimneyBraced = false;
            state.HandL = MakeHold(ladderPoint + (up * 0.40f - ladRight * 0.22f).ToDouble(), flatN, ladder, isLadder: true);
            state.HandR = MakeHold(ladderPoint + (up * 0.40f + ladRight * 0.22f).ToDouble(), flatN, ladder, isLadder: true);
            state.FootL = MakeHold(ladderPoint + (-up * 0.42f - ladRight * 0.18f).ToDouble(), flatN, ladder, isLadder: true);
            state.FootR = MakeHold(ladderPoint + (-up * 0.42f + ladRight * 0.18f).ToDouble(), flatN, ladder, isLadder: true);
            state.SkillCheckTimer = SkillCheckInterval;
            ApplyState(entity, state);
            move.Mode = MovementMode.Scramble;
            move.WallNormal = flatN;
            move.Yaw = CombatMovementSystem.YawOf(up, -flatN);
            move.ClimbVelocity = Vector2.Zero;
            move.Grounded = false;
            move.WeaponTucked = true;
            return true;
        }

        // Only auto-engage non-ladder scramble when walking is actually blocked by an obstacle or when no floor is ahead.
        bool noFloorAhead = move.Grounded && wish.LengthSquared() > 0.09f && !HasWalkableFloorAhead(pos, up, Vector3.Normalize(wish));
        if (!blockedByWall && !noFloorAhead) return false;
        // Stairs are walked up, not climbed.
        if (IsStairAhead(pos, up, Vector3.Normalize(wish), move.StepHeight)) return false;

        Vector3 dir = wish.LengthSquared() > 0.01f ? Vector3.Normalize(wish) : forward;
        Vector3 right = SafeCross(dir, up, Vector3.UnitX);
        Vector3D<double> torso = pos + (up * 0.85f).ToDouble();

        // Check opposing-wall chimney bracing first (two opposing walls < 1.35m apart)
        bool chimney = TryDetectChimney(torso, right, up, out var chimL, out var chimR);

        state.ActiveLadder = Entity.Null;
        state.ActiveStepLimb = -1;
        state.ChimneyBraced = chimney;

        if (chimney)
        {
            state.HandL = chimL;
            state.HandR = chimR;
            state.FootL = ProbeRawSide(torso + (-up * 0.45f).ToDouble(), -right, up);
            state.FootR = ProbeRawSide(torso + (-up * 0.45f).ToDouble(), right, up);
        }
        else
        {
            // Feature-only probing with strict ipsilateral lane validation so limbs start uncrossed and anatomical.
            state.HandL = ProbeFeatureHold(0, torso + (up * 0.36f - right * 0.28f).ToDouble(), torso, dir, -right, right, up, in state);
            state.HandR = ProbeFeatureHold(1, torso + (up * 0.36f + right * 0.28f).ToDouble(), torso, dir,  right, right, up, in state);
            state.FootL = ProbeFeatureHold(2, torso + (-up * 0.44f - right * 0.22f).ToDouble(), torso, dir, -right, right, up, in state);
            state.FootR = ProbeFeatureHold(3, torso + (-up * 0.44f + right * 0.22f).ToDouble(), torso, dir,  right, right, up, in state);
        }

        // Require at least one real hand hold + two total real feature holds (sheer flat walls will have 0!).
        if (state.ValidHoldCount < 2 || (!state.HandL.Valid && !state.HandR.Valid)) return false;

        Vector3 dominantN = ComputeDominantNormal(in state, up, -dir);
        // Guarantee the climber faces INTO the wall/truss they approached (never backwards away from it!)
        if (Vector3.Dot(dominantN, -dir) < 0f) dominantN = -dominantN;
        state.SkillCheckTimer = SkillCheckInterval;
        ApplyState(entity, state);
        move.Mode = MovementMode.Scramble;
        move.WallNormal = dominantN;
        move.Yaw = CombatMovementSystem.YawOf(up, -dominantN);
        if (entity.Has<TransformComponent>())
            entity.Get<TransformComponent>().Rotation = CombatMovementSystem.Orientation(up, move.Yaw);
        move.ClimbVelocity = Vector2.Zero;
        move.Grounded = false;
        move.WeaponTucked = true;
        return true;
    }

    public void StepScramble(
        Entity entity,
        ref CombatMovementComponent move,
        ref TransformComponent transform,
        Vector3D<double> pos,
        Vector3 up,
        Vector3 wish,
        in MovementIntent intent,
        float dt)
    {
        if (!entity.Has<ScrambleStateComponent>())
        {
            move.Mode = MovementMode.Airborne;
            return;
        }

        ref var state = ref entity.Get<ScrambleStateComponent>();
        move.WeaponTucked = true;
        move.ClearanceHeight = 0.75f;
        move.Grounded = false;

        // Track moving vehicles / ships in local space
        SyncHoldAnchor(ref state.HandL);
        SyncHoldAnchor(ref state.HandR);
        SyncHoldAnchor(ref state.FootL);
        SyncHoldAnchor(ref state.FootR);

        // Smoothly damp WallNormal (NEVER flip backwards 180° onto a top/opposite lip!)
        Vector3 curNormal = move.WallNormal.LengthSquared() > 1e-4f ? Vector3.Normalize(move.WallNormal) : -Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        Vector3 targetNormal = ComputeDominantNormal(in state, up, curNormal);
        if (Vector3.Dot(targetNormal, curNormal) < 0.15f) targetNormal = curNormal;
        Vector3 blendedN = Vector3.Lerp(curNormal, targetNormal, Math.Clamp(dt * 3.5f, 0f, 1f));
        Vector3 wallNormal = FlattenNormal(blendedN, up, curNormal);
        move.WallNormal = wallNormal;

        Vector3 into = -wallNormal;
        Vector3 wallRight = SafeCross(into, up, Vector3.UnitX);
        move.Yaw = CombatMovementSystem.YawOf(up, into);

        // Kick-off exit: press Jump while holding back (S)
        if (intent.Jump && intent.Move.Y < -0.25f)
        {
            move.Velocity = wallNormal * 3.2f + up * MathF.Max(3.0f, move.JumpSpeed * 0.62f);
            move.Yaw = CombatMovementSystem.YawOf(up, wallNormal);
            ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.40f);
            transform.Position = pos;
            return;
        }

        int freeHands = ClimbMovementSystem.FreeHands(entity);
        bool onLadder = state.ActiveLadder.IsAlive() && state.ActiveLadder.Has<LadderComponent>();

        // 1. Blood-flow / oxygen exertion (stamina via CirculationComponent)
        float oxygen = OxygenOf(entity);
        if (entity.Has<CirculationComponent>())
        {
            float baseDraw = onLadder ? 0.012f : (state.ChimneyBraced ? 0.065f : 0.045f);
            float handMult = freeHands >= 2 ? 1.0f : freeHands == 1 ? 1.45f : 1.90f;
            float moveMult = (wish.LengthSquared() > 0.02f || intent.Jump || intent.Duck) ? 1.0f : 0.25f;
            entity.Get<CirculationComponent>().LimbDraw += baseDraw * handMult * moveMult;
        }
        if (oxygen <= 0.22f)
        {
            ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.8f);
            transform.Position = pos;
            return;
        }

        // 2. Stage 5C External-Force Grip Stability (gravity - ship/vehicle G-force + wind + slipstream) +
        //    8-contact proximal knee/elbow truss bracing + Pure-Automatic 3-Stage Slip -> Flail-to-Catch Cascade!
        if (!onLadder)
        {
            // Detect 3D truss-interior threading (tight overhead ceiling 0.50..1.35m + surrounding struts) or under-beam sloth!
            ProbeProximalBracesAndPosture(ref state, pos, up, into, wallRight);
            move.ClearanceHeight = state.Posture == TrussPosture.TrussInteriorCrawl ? 0.52f : 0.75f;

            // Compute real external destabilizing load: gravity - moving ship/vehicle acceleration + wind + airstream!
            float massKg = move.Mass > 20f ? move.Mass : 75f;
            float grav = move.Gravity * MathF.Max(0.2f, move.Weight);
            Vector3 anchorAccel = ComputeAnchorAcceleration(ref state, dt);
            Vector3 windPush = _wind != null && _wind.Field.Any ? _wind.Field.PushAt(pos + (up * 0.9f).ToDouble(), move.Velocity) : Vector3.Zero;
            Vector3 streamPush = _stream != null ? _stream.PushAt(pos + (up * 0.9f).ToDouble(), move.Velocity) : Vector3.Zero;
            Vector3 totalLoadN = (-up * grav - anchorAccel) * massKg + (windPush + streamPush) * (massKg * 0.45f);

            var limbCond = entity.Has<LimbConditionComponent>() ? entity.Get<LimbConditionComponent>() : default;
            bool hasCond = entity.Has<LimbConditionComponent>();
            float fnArmL = hasCond ? limbCond.Function(Limb.ArmL) : 1f;
            float fnArmR = hasCond ? limbCond.Function(Limb.ArmR) : 1f;
            float fnLegL = hasCond ? limbCond.Function(Limb.LegL) : 1f;
            float fnLegR = hasCond ? limbCond.Function(Limb.LegR) : 1f;

            GripStabilitySolver.StepExternalForceGrip(
                ref state, totalLoadN, Quaternion.Inverse(transform.Rotation), massKg, grav,
                fnArmL, fnArmR, fnLegL, fnLegR, dt, out int peeledLimb);

            if (peeledLimb >= 0 && state.SlipState == ClimbSlipState.Stable)
            {
                TriggerLimbSlip(ref state, ref move, peeledLimb);
            }

            // Step pure-automatic 3-stage Slip -> FlailToCatch -> Dynamic ShockCatch recovery!
            if (state.SlipState != ClimbSlipState.Stable)
            {
                if (StepAutomaticSlipAndFlail(entity, ref state, ref move, ref pos, up, into, wallRight, wallNormal, massKg, grav, freeHands, dt))
                {
                    transform.Position = pos;
                    return;
                }
            }

            state.SkillCheckTimer -= dt;
            if (state.SkillCheckTimer <= 0f && state.SlipState == ClimbSlipState.Stable)
            {
                state.SkillCheckTimer = SkillCheckInterval;
                Entity surface = state.HandL.Valid ? state.HandL.Anchor : state.HandR.Anchor;
                int hypoxiaPenalty = oxygen < 0.65f ? (int)((0.65f - oxygen) * 75f) : 0;
                int fatiguePenalty = state.GripStamina < 0.35f ? (int)((0.35f - state.GripStamina) * 60f) : 0;
                int penalty = (state.ChimneyBraced ? 5 : 0) + hypoxiaPenalty + fatiguePenalty - (state.ValidProximalCount > 0 ? 10 : 0);
                if (!_climbs.CheckClimbSkill(entity, surface, penalty))
                {
                    int weakest = GripStabilitySolver.FindWeakestActiveContact(in state);
                    if (weakest >= 0) TriggerLimbSlip(ref state, ref move, weakest);
                }
            }
        }

        // 3. Deliberate, slow 4-point traversal
        float handSpeedFactor = onLadder ? 1.0f : (freeHands >= 2 ? 1.0f : freeHands == 1 ? 0.72f : 0.48f);
        float speed = (onLadder ? state.ActiveLadder.Get<LadderComponent>().ClimbSpeed : BaseScrambleSpeed) * handSpeedFactor;
        Vector3 move3D = Vector3.Zero;

        if (onLadder)
        {
            var ladder = state.ActiveLadder.Get<LadderComponent>();
            var lt = state.ActiveLadder.Get<TransformComponent>();
            Vector3D<double> botW = lt.Position + Vector3.Transform(ladder.LocalBottom, lt.Rotation).ToDouble();
            Vector3D<double> topW = lt.Position + Vector3.Transform(ladder.LocalTop, lt.Rotation).ToDouble();
            Vector3 ladderUp = Vector3.Normalize((topW - botW).ToFloat());
            float vertInput = intent.Move.Y;
            move3D = ladderUp * (vertInput * speed);
            pos += (move3D * dt).ToDouble();
            move.ClimbVelocity = new Vector2(0f, vertInput * speed);
            move.ClimbTravel += new Vector2(0f, MathF.Abs(vertInput * speed) * dt);

            // Step rungs smoothly
            AdvanceSingleLimbStep(ref state, pos, up, into, wallRight, move3D, dt, isLadder: true);

            double along = Vector3D.Dot(pos - botW, ladderUp.ToDouble());
            double totalLen = (topW - botW).Length;
            if (along >= totalLen - 0.15 && vertInput > 0.1f)
            {
                Vector3 facingW = Vector3.Normalize(Vector3.Transform(ladder.Facing, lt.Rotation));
                pos = topW - (facingW * 0.45f).ToDouble() + (up * 0.05f).ToDouble();
                transform.Position = pos;
                ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.35f, landed: true);
                return;
            }
            if (along <= 0.05 && vertInput < -0.1f)
            {
                ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.35f, landed: true);
                transform.Position = pos;
                return;
            }
        }
        else
        {
            // Surface-plane controls: W/Space climbs up, S/Ctrl climbs down, A/D traverses sideways along the bar/truss/rim
            float climbUp = Math.Clamp(intent.Move.Y + (intent.Jump ? 0.75f : 0f) - (intent.Duck ? 0.75f : 0f), -1f, 1f);
            float climbSide = Math.Clamp(intent.Move.X, -1f, 1f);
            Vector2 localInput = new(climbSide, climbUp);
            if (localInput.LengthSquared() > 1f) localInput = Vector2.Normalize(localInput);

            Vector2 targetClimbVel = localInput * speed;
            move.ClimbVelocity = Vector2.Lerp(move.ClimbVelocity, targetClimbVel, Math.Clamp(dt * 8f, 0f, 1f));
            move.ClimbTravel += new Vector2(MathF.Abs(move.ClimbVelocity.X) * dt, MathF.Abs(move.ClimbVelocity.Y) * dt);

            move3D = wallRight * move.ClimbVelocity.X + up * move.ClimbVelocity.Y;

            // Multi-height swept collision from CURRENT pos — prevents ALL phasing through bars, walls, or cockpits!
            Vector3 delta = SweepAndSlide(pos, move3D * dt, up);

            // Floor safety check when descending
            if (Vector3.Dot(delta, up) < -1e-4f)
            {
                float downDist = -Vector3.Dot(delta, up);
                if (Core.WorldQuery.RaycastWorld(pos + (up * 0.45f).ToDouble(), -up, 0.45f + downDist + 0.06f, out var floor)
                    && Vector3.Dot(floor.Normal, up) > 0.60f)
                {
                    pos = pos + (up * (0.45f - floor.Distance)).ToDouble();
                    transform.Position = pos;
                    ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.25f, landed: true);
                    return;
                }
            }

            pos += delta.ToDouble();

            // Gentle top-out mantle when climbing over the top of a truss/cockpit rim/ledge
            if (climbUp > 0.25f)
            {
                Vector3D<double> chestRay = pos + (up * 1.15f).ToDouble();
                if (!Core.WorldQuery.RaycastWorld(chestRay, into, 0.65f, out _))
                {
                    Vector3D<double> topProbe = pos + (up * 1.15f + into * 0.55f).ToDouble();
                    if (Core.WorldQuery.RaycastWorld(topProbe, -up, 1.25f, out var topDeck) && Vector3.Dot(topDeck.Normal, up) > 0.65f)
                    {
                        pos = topProbe - (up * topDeck.Distance).ToDouble() + (up * 0.04f).ToDouble();
                        transform.Position = pos;
                        ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.35f, landed: true);
                        return;
                    }
                }
            }

            // Deliberate 1-limb-at-a-time stepping onto fresh real feature holds (poles, trusses, edges, rungs)
            AdvanceSingleLimbStep(ref state, pos, up, into, wallRight, move3D, dt, isLadder: false);

            // Invalidate any hold that somehow stretched past physical arm/leg reach
            PruneOverstretchedHold(ref state.HandL, pos + (up * 1.20f).ToDouble());
            PruneOverstretchedHold(ref state.HandR, pos + (up * 1.20f).ToDouble());
            PruneOverstretchedHold(ref state.FootL, pos + (up * 0.45f).ToDouble());
            PruneOverstretchedHold(ref state.FootR, pos + (up * 0.45f).ToDouble());

            if (state.TotalContactCount < 2 && state.SlipState == ClimbSlipState.Stable)
            {
                // Lost support polygon -> enter pure-automatic Flail-to-Catch rather than silently vanishing off the truss!
                state.SlipState = ClimbSlipState.FlailToCatch;
                state.SlipStateTimer = 0f;
                state.FlailDropSpeed = MathF.Max(1.2f, -Vector3.Dot(move.Velocity, up));
            }
        }

        transform.Position = pos;
        transform.Rotation = CombatMovementSystem.Orientation(up, move.Yaw);
        move.Velocity = move3D;
    }

    public void TickCooldown(Entity entity, ref CombatMovementComponent move, float dt)
    {
        if (entity.Has<ScrambleStateComponent>())
        {
            ref var st = ref entity.Get<ScrambleStateComponent>();
            if (st.ReengageCooldown > 0f) st.ReengageCooldown = MathF.Max(0f, st.ReengageCooldown - dt);
        }
    }

    private void AdvanceSingleLimbStep(
        ref ScrambleStateComponent state,
        Vector3D<double> pos,
        Vector3 up,
        Vector3 into,
        Vector3 right,
        Vector3 move3D,
        float dt,
        bool isLadder)
    {
        // Advance currently stepping limb
        if (state.ActiveStepLimb >= 0)
        {
            ref ScrambleHold active = ref GetLimbRef(ref state, state.ActiveStepLimb);
            active.StepProgress = MathF.Min(1f, active.StepProgress + dt / StepDuration);
            if (active.StepProgress >= 1f) state.ActiveStepLimb = -1;
            return;
        }

        // All 4 limbs planted: find the single limb most urgent to step (crossed/invalid limbs get immediate priority,
        // otherwise the limb furthest from its clamped ipsilateral shoulder/hip socket).
        Vector3D<double> torso = pos + (up * 0.85f).ToDouble();
        ReadOnlySpan<Vector3D<double>> idealSockets =
        [
            ComputeIdealSocket(0, torso, up, right, move3D),
            ComputeIdealSocket(1, torso, up, right, move3D),
            ComputeIdealSocket(2, torso, up, right, move3D),
            ComputeIdealSocket(3, torso, up, right, move3D)
        ];

        int worstLimb = -1;
        double worstScore = StepTriggerStretch;
        for (int i = 0; i < 4; i++)
        {
            var h = GetLimbRef(ref state, i);
            double score;
            if (!h.Valid)
                score = 99.0;
            else if (!isLadder && !IsValidLimbHold(i, h.WorldPoint, torso, up, into, right, in state, state.ChimneyBraced))
                score = 10.0 + (h.WorldPoint - idealSockets[i]).Length; // immediately uncross any drifting limb!
            else
                score = (h.WorldPoint - idealSockets[i]).Length;

            if (score > worstScore)
            {
                worstScore = score;
                worstLimb = i;
            }
        }
        if (worstLimb < 0) return;

        Vector3 sideDir = (worstLimb == 0 || worstLimb == 2) ? -right : right;
        ScrambleHold nextHold;
        if (isLadder && state.ActiveLadder.IsAlive())
        {
            var lt = state.ActiveLadder.Get<TransformComponent>();
            var lad = state.ActiveLadder.Get<LadderComponent>();
            Vector3 flatN = FlattenNormal(Vector3.Transform(lad.Facing, lt.Rotation), up, -into);
            nextHold = MakeHold(idealSockets[worstLimb] + (into * 0.28f).ToDouble(), flatN, state.ActiveLadder, isLadder: true);
        }
        else if (state.ChimneyBraced)
        {
            nextHold = ProbeRawSide(idealSockets[worstLimb], sideDir, up);
        }
        else
        {
            nextHold = ProbeFeatureHold(worstLimb, idealSockets[worstLimb], torso, into, sideDir, right, up, in state);
        }

        if (nextHold.Valid)
        {
            ref ScrambleHold target = ref GetLimbRef(ref state, worstLimb);
            nextHold.PrevWorldPoint = target.Valid ? target.WorldPoint : idealSockets[worstLimb];
            nextHold.StepProgress = 0f;
            target = nextHold;
            state.ActiveStepLimb = worstLimb;
        }
    }

    private Vector3 SweepAndSlide(Vector3D<double> pos, Vector3 delta, Vector3 up)
    {
        if (delta.LengthSquared() < 1e-8f) return delta;
        float dist = delta.Length();
        Vector3 dir = delta / dist;
        ReadOnlySpan<float> heights = [0.22f, 0.62f, 1.02f, 1.38f];

        for (int pass = 0; pass < 2; pass++)
        {
            for (int h = 0; h < heights.Length; h++)
            {
                Vector3D<double> probeO = pos + (up * heights[h]).ToDouble();
                if (Core.WorldQuery.RaycastWorld(probeO, dir, dist + ScrambleTorsoRadius, out var hit))
                {
                    float intoDot = Vector3.Dot(delta, -hit.Normal);
                    if (intoDot > 0f)
                    {
                        delta += hit.Normal * (intoDot + 0.002f);
                        if (delta.LengthSquared() < 1e-8f) return Vector3.Zero;
                        dist = delta.Length();
                        dir = delta / dist;
                    }
                }
            }
        }
        return delta;
    }

    private static void PruneOverstretchedHold(ref ScrambleHold hold, Vector3D<double> socket)
    {
        if (hold.Valid && (hold.WorldPoint - socket).Length > MaxHoldStretch)
            hold.Valid = false;
    }

    private static ref ScrambleHold GetLimbRef(ref ScrambleStateComponent s, int idx)
    {
        switch (idx)
        {
            case 0: return ref s.HandL;
            case 1: return ref s.HandR;
            case 2: return ref s.FootL;
            default: return ref s.FootR;
        }
    }

    /// <summary>
    /// Probes ONLY real graspable features on the limb's own ipsilateral side: poles/truss struts (open air beside),
    /// rims/ledges/cockpit lips (open air above), or horizontal/angled bars/rungs. Smooth sheer flat walls and
    /// cross-body holds are strictly REJECTED!
    /// </summary>
    private ScrambleHold ProbeFeatureHold(
        int limbIndex,
        Vector3D<double> origin,
        Vector3D<double> torso,
        Vector3 forward,
        Vector3 side,
        Vector3 right,
        Vector3 up,
        in ScrambleStateComponent state)
    {
        // First check explicit craft hatch coaming rims, boat gunwales & FrameGraph grab rails (ipsilateral-validated!)
        if (Asswipe.Shared.Systems.Craft.CraftInteriorSystem.TryFindRimHold(
                Core.World, origin + (forward * 0.25f).ToDouble(), LimbReach, out var rimWorld, out var rimNormal)
            && IsValidLimbHold(limbIndex, rimWorld, torso, up, forward, right, in state, chimneyBraced: false))
        {
            return MakeHold(rimWorld, rimNormal, Entity.Null, isLadder: false);
        }

        ReadOnlySpan<Vector3> dirs =
        [
            forward,
            Vector3.Normalize(forward + side * 0.35f),
            Vector3.Normalize(forward + side * 0.65f),
            Vector3.Normalize(forward + up * 0.35f),
            Vector3.Normalize(forward - up * 0.35f),
            Vector3.Normalize(forward + side * 0.30f + up * 0.28f),
            Vector3.Normalize(forward + side * 0.30f - up * 0.28f),
            side
        ];

        float bestScore = float.MaxValue;
        WorldHit best = default;
        Vector3D<double> bestPt = default;
        bool found = false;

        for (int i = 0; i < dirs.Length; i++)
        {
            if (!Core.WorldQuery.RaycastWorld(origin, dirs[i], LimbReach, out var hit)) continue;
            Vector3D<double> hitPt = origin + (dirs[i] * hit.Distance).ToDouble();
            if (!IsValidLimbHold(limbIndex, hitPt, torso, up, forward, right, in state, chimneyBraced: false)) continue;
            if (!IsGraspableFeature(origin, hitPt, hit.Normal, up, side)) continue;
            // Prefer holds close to the limb's ideal socket so hands/feet land naturally without reaching across the body.
            float score = hit.Distance + (float)(hitPt - origin).Length * 0.35f;
            if (score >= bestScore) continue;
            bestScore = score;
            best = hit;
            bestPt = hitPt;
            found = true;
        }
        return found ? MakeHold(bestPt, best.Normal, best.Surface, isLadder: false) : default;
    }

    private bool IsGraspableFeature(Vector3D<double> origin, Vector3D<double> hitPt, Vector3 normal, Vector3 up, Vector3 side)
    {
        // 1. Flat or angled step / bar top / rung (can place foot or hand on top)
        if (Vector3.Dot(normal, up) > 0.42f) return true;

        Vector3 into = -normal;
        Vector3 horiz = SafeCross(into, up, side);
        Vector3D<double> back = hitPt + (normal * 0.14f).ToDouble();

        // 2. Ledge / cockpit rim / rail top: open air 0.22m above the contact point!
        if (!Core.WorldQuery.RaycastWorld(back + (up * 0.22f).ToDouble(), into, 0.34f, out _))
            return true;

        // 3. Thin pole / truss strut / roll-cage bar / corner: open air 0.26m to the left OR right!
        if (!Core.WorldQuery.RaycastWorld(back + (horiz * 0.26f).ToDouble(), into, 0.34f, out _)
         || !Core.WorldQuery.RaycastWorld(back - (horiz * 0.26f).ToDouble(), into, 0.34f, out _))
            return true;

        // Otherwise it's a smooth sheer flat wall -> reject!
        return false;
    }

    /// <summary>Over the torso (m). The lintel of a door is lower than this.</summary>
    private const float LintelHeight = 2.2f;

    private bool TryDetectChimney(Vector3D<double> torso, Vector3 right, Vector3 up, out ScrambleHold leftHold, out ScrambleHold rightHold)
    {
        leftHold = default;
        rightHold = default;
        if (!Core.WorldQuery.RaycastWorld(torso, -right, 0.72f, out var hitL)) return false;
        if (!Core.WorldQuery.RaycastWorld(torso,  right, 0.72f, out var hitR)) return false;
        if (Vector3.Dot(hitL.Normal, hitR.Normal) > -0.60f) return false;
        // A gap with something right over it is a doorway or a window, and there is nowhere to climb.
        if (Core.WorldQuery.RaycastWorld(torso, up, LintelHeight, out _)) return false;
        leftHold = MakeHold(torso + (-right * hitL.Distance).ToDouble(), hitL.Normal, hitL.Surface, isLadder: false);
        rightHold = MakeHold(torso + (right * hitR.Distance).ToDouble(), hitR.Normal, hitR.Surface, isLadder: false);
        return true;
    }

    private ScrambleHold ProbeRawSide(Vector3D<double> origin, Vector3 sideDir, Vector3 up)
    {
        if (Core.WorldQuery.RaycastWorld(origin, sideDir, 0.78f, out var hit))
            return MakeHold(origin + (sideDir * hit.Distance).ToDouble(), hit.Normal, hit.Surface, isLadder: false);
        return default;
    }

    private static float OxygenOf(Entity entity) =>
        entity.Has<CirculationComponent>() && entity.Get<CirculationComponent>().Initialized
            ? entity.Get<CirculationComponent>().Oxygen
            : 1f;

    private static Vector3 SafeCross(Vector3 a, Vector3 b, Vector3 fallback)
    {
        Vector3 c = Vector3.Cross(a, b);
        return c.LengthSquared() > 1e-6f ? Vector3.Normalize(c) : fallback;
    }

    private static Vector3 FlattenNormal(Vector3 n, Vector3 up, Vector3 fallback)
    {
        Vector3 flat = n - up * Vector3.Dot(n, up);
        if (flat.LengthSquared() > 1e-5f) return Vector3.Normalize(flat);
        Vector3 fb = fallback - up * Vector3.Dot(fallback, up);
        return fb.LengthSquared() > 1e-5f ? Vector3.Normalize(fb) : Vector3.UnitZ;
    }

    private static Vector3 ComputeDominantNormal(in ScrambleStateComponent state, Vector3 up, Vector3 fallback)
    {
        Vector3 sum = Vector3.Zero;
        if (state.HandL.Valid) sum += state.HandL.Normal;
        if (state.HandR.Valid) sum += state.HandR.Normal;
        if (state.FootL.Valid) sum += state.FootL.Normal * 0.5f;
        if (state.FootR.Valid) sum += state.FootR.Normal * 0.5f;
        return FlattenNormal(sum, up, fallback);
    }

    private void ReleaseScramble(ref CombatMovementComponent move, ref ScrambleStateComponent state, ref Vector3D<double> pos, Vector3 wallNormal, float cooldown, bool landed = false)
    {
        state.ActiveLadder = Entity.Null;
        state.ActiveStepLimb = -1;
        state.HandL.Valid = state.HandR.Valid = state.FootL.Valid = state.FootR.Valid = false;
        state.KneeL.Valid = state.KneeR.Valid = state.ElbowL.Valid = state.ElbowR.Valid = false;
        state.ChimneyBraced = false;
        state.Posture = TrussPosture.ExteriorClimb;
        state.SlipState = ClimbSlipState.Stable;
        state.SlipStateTimer = 0f;
        state.FlailDropSpeed = 0f;
        state.HasAnchorKinematics = false;
        state.ReengageCooldown = cooldown;
        move.ClimbVelocity = Vector2.Zero;
        move.SlipTimer = 0f;
        if (landed)
        {
            move.Mode = MovementMode.Free;
            move.Grounded = true;
            move.Velocity = Vector3.Zero;
        }
        else
        {
            pos += (wallNormal * 0.10f).ToDouble();
            move.Mode = MovementMode.Airborne;
            move.Grounded = false;
        }
    }

    /// <summary>The floor ahead rises in steps a character can take, one after the other.</summary>
    private bool IsStairAhead(Vector3D<double> pos, Vector3 up, Vector3 dir, float stepHeight)
    {
        const float stride = 0.3f;
        const int strides = 3;
        float height = 0f;
        for (int i = 1; i <= strides; i++)
        {
            float from = height + stepHeight + 0.1f;
            var start = pos + (dir * (stride * i) + up * from).ToDouble();
            if (!Core.WorldQuery.RaycastWorld(start, -up, stepHeight * 2f + 0.1f, out var hit) || Vector3.Dot(hit.Normal, up) < 0.7f) return false;
            height = from - hit.Distance;
        }
        return height > stepHeight * 0.5f;
    }

    private bool HasWalkableFloorAhead(Vector3D<double> pos, Vector3 up, Vector3 dir)
    {
        Vector3D<double> probe = pos + (dir * 0.55f + up * 0.45f).ToDouble();
        return Core.WorldQuery.RaycastWorld(probe, -up, 0.85f, out var hit) && Vector3.Dot(hit.Normal, up) > 0.65f;
    }

    private static ScrambleHold MakeHold(Vector3D<double> worldPt, Vector3 normal, Entity anchor, bool isLadder)
    {
        Vector3 localOff = Vector3.Zero;
        if (anchor.IsAlive() && anchor.Has<TransformComponent>())
        {
            var at = anchor.Get<TransformComponent>();
            Quaternion inv = Quaternion.Conjugate(at.Rotation);
            localOff = Vector3.Transform((worldPt - at.Position).ToFloat(), inv);
        }
        return new ScrambleHold
        {
            Valid = true,
            WorldPoint = worldPt,
            PrevWorldPoint = worldPt,
            StepProgress = 1f,
            Normal = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY,
            Anchor = anchor,
            LocalOffset = localOff,
            IsLadder = isLadder
        };
    }

    private static void SyncHoldAnchor(ref ScrambleHold hold)
    {
        if (!hold.Valid || !hold.Anchor.IsAlive() || !hold.Anchor.Has<TransformComponent>()) return;
        var at = hold.Anchor.Get<TransformComponent>();
        Vector3D<double> updated = at.Position + Vector3.Transform(hold.LocalOffset, at.Rotation).ToDouble();
        hold.WorldPoint = updated;
        if (hold.StepProgress >= 0.999f) hold.PrevWorldPoint = updated;
    }

    private bool TryFindLadder(Vector3D<double> chest, Vector3 forward, out Entity found, out Vector3D<double> closestPt, out Vector3 normal)
    {
        found = Entity.Null;
        closestPt = default;
        normal = Vector3.UnitZ;
        if (_cachedLadders.Count == 0) return false;

        Entity best = Entity.Null;
        Vector3D<double> bestPt = default;
        Vector3 bestNorm = Vector3.UnitZ;
        double bestDistSq = 0.85 * 0.85;

        for (int i = 0; i < _cachedLadders.Count; i++)
        {
            var (e, bot, top, ladNorm) = _cachedLadders[i];
            Vector3D<double> seg = top - bot;
            double lenSq = seg.LengthSquared;
            if (lenSq < 1e-4) continue;
            double u = Math.Clamp(Vector3D.Dot(chest - bot, seg) / lenSq, 0.0, 1.0);
            Vector3D<double> pt = bot + seg * u;
            double dSq = (chest - pt).LengthSquared;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = e;
                bestPt = pt;
                bestNorm = ladNorm;
            }
        }

        found = best;
        closestPt = bestPt;
        normal = bestNorm;
        return best != Entity.Null;
    }

    private void ProbeProximalBracesAndPosture(ref ScrambleStateComponent state, Vector3D<double> pos, Vector3 up, Vector3 into, Vector3 right)
    {
        Vector3D<double> torso = pos + (up * 0.72f).ToDouble();
        bool lowCeiling = Core.WorldQuery.RaycastWorld(torso, up, 0.72f, out _);
        bool floorBelow = Core.WorldQuery.RaycastWorld(torso, -up, 0.82f, out var lowChord);
        bool barAbove = Core.WorldQuery.RaycastWorld(pos + (up * 1.65f).ToDouble(), up, 0.45f, out var topChord);
        bool openBelow = !Core.WorldQuery.RaycastWorld(pos + (up * 0.35f).ToDouble(), -up, 1.10f, out _);

        if (lowCeiling && floorBelow)
            state.Posture = TrussPosture.TrussInteriorCrawl;
        else if (barAbove && openBelow && !state.FootL.Valid && !state.FootR.Valid)
            state.Posture = TrussPosture.UnderBeamSloth;
        else
            state.Posture = TrussPosture.ExteriorClimb;

        // Probe proximal Knee & Elbow structural braces on nearby truss chords / girders!
        ScrambleHold ProbeBrace(Vector3D<double> o, Vector3 dir)
        {
            if (Core.WorldQuery.RaycastWorld(o, dir, 0.55f, out var h))
            {
                var hold = MakeHold(o + (dir * h.Distance).ToDouble(), h.Normal, h.Surface, isLadder: false);
                hold.Kind = HoldKind.ProximalBrace;
                return hold;
            }
            return default;
        }

        if (state.Posture == TrussPosture.TrussInteriorCrawl)
        {
            state.ElbowL = ProbeBrace(torso + (into * 0.32f - right * 0.24f).ToDouble(), -up);
            state.ElbowR = ProbeBrace(torso + (into * 0.32f + right * 0.24f).ToDouble(), -up);
            state.KneeL = ProbeBrace(pos + (up * 0.32f - right * 0.20f).ToDouble(), -up);
            state.KneeR = ProbeBrace(pos + (up * 0.32f + right * 0.20f).ToDouble(), -up);
        }
        else if (state.Posture == TrussPosture.UnderBeamSloth)
        {
            state.KneeL = ProbeBrace(pos + (up * 1.45f - right * 0.16f).ToDouble(), up);
            state.KneeR = ProbeBrace(pos + (up * 1.45f + right * 0.16f).ToDouble(), up);
            state.ElbowL.Valid = state.ElbowR.Valid = false;
        }
        else
        {
            state.KneeL = ProbeBrace(pos + (up * 0.55f - right * 0.18f).ToDouble(), into);
            state.KneeR = ProbeBrace(pos + (up * 0.55f + right * 0.18f).ToDouble(), into);
            state.ElbowL.Valid = state.ElbowR.Valid = false;
        }
    }

    private static Vector3 ComputeAnchorAcceleration(ref ScrambleStateComponent state, float dt)
    {
        Vector3D<double> anchorW = state.HandL.Valid ? state.HandL.WorldPoint
            : state.HandR.Valid ? state.HandR.WorldPoint
            : Vector3D<double>.Zero;
        if (anchorW.LengthSquared < 1e-4 || dt <= 1e-4f)
        {
            state.HasAnchorKinematics = false;
            return Vector3.Zero;
        }
        if (!state.HasAnchorKinematics)
        {
            state.PrevAnchorWorld = anchorW;
            state.PrevAnchorVel = Vector3.Zero;
            state.HasAnchorKinematics = true;
            return Vector3.Zero;
        }
        Vector3 vel = (anchorW - state.PrevAnchorWorld).ToFloat() / dt;
        Vector3 acc = (vel - state.PrevAnchorVel) / dt;
        state.PrevAnchorWorld = anchorW;
        state.PrevAnchorVel = vel;
        float mag = acc.Length();
        return mag > 45f ? acc * (45f / mag) : acc; // Clamp physics teleport spikes
    }

    private static void TriggerLimbSlip(ref ScrambleStateComponent state, ref CombatMovementComponent move, int limbIndex)
    {
        ref ScrambleHold h = ref GetLimbRef(ref state, limbIndex);
        h.Valid = false;
        state.SlippedLimbIndex = limbIndex;
        state.SlipStateTimer = 0f;
        move.SlipTimer = 0.42f;
        // If >= 2 contacts remain (including proximal knee/elbow hooks!), single-limb slip swings & recovers;
        // otherwise enter pure-automatic Flail-to-Catch!
        if (state.TotalContactCount >= 2 && (state.HandL.Valid || state.HandR.Valid || state.ValidProximalCount >= 2))
        {
            state.SlipState = ClimbSlipState.SingleLimbSlip;
        }
        else
        {
            state.SlipState = ClimbSlipState.FlailToCatch;
            state.FlailDropSpeed = 1.4f;
        }
    }

    private bool StepAutomaticSlipAndFlail(
        Entity entity,
        ref ScrambleStateComponent state,
        ref CombatMovementComponent move,
        ref Vector3D<double> pos,
        Vector3 up,
        Vector3 into,
        Vector3 right,
        Vector3 wallNormal,
        float massKg,
        float gravity,
        int freeHands,
        float dt)
    {
        state.SlipStateTimer += dt;
        move.SlipTimer = MathF.Max(0f, move.SlipTimer - dt);

        if (state.SlipState == ClimbSlipState.SingleLimbSlip)
        {
            // Brief downward jolt + pendulum swing on remaining contacts, then settle back to Stable!
            float drop = 0.45f * (1f - Math.Clamp(state.SlipStateTimer / 0.36f, 0f, 1f)) * dt;
            if (Core.WorldQuery.RaycastWorld(pos + (up * 0.45f).ToDouble(), -up, 0.45f + drop + 0.06f, out var fl) && Vector3.Dot(fl.Normal, up) > 0.55f)
            {
                pos += (up * (0.45f - fl.Distance)).ToDouble();
                ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.35f, landed: true);
                return true;
            }
            pos -= (up * drop).ToDouble();
            if (state.SlipStateTimer >= 0.38f)
            {
                state.SlipState = ClimbSlipState.Stable;
                state.SlipStateTimer = 0f;
            }
            return false;
        }

        if (state.SlipState == ClimbSlipState.ShockCatch)
        {
            if (state.SlipStateTimer >= 0.32f)
            {
                state.SlipState = ClimbSlipState.Stable;
                state.SlipStateTimer = 0f;
            }
            return false;
        }

        // Pure-Automatic FlailToCatch: fall under gravity while arms reflexively sweep for the nearest reachable bar/ledge after ~0.18s!
        state.FlailDropSpeed += gravity * dt;
        float fallStep = state.FlailDropSpeed * dt;
        if (Core.WorldQuery.RaycastWorld(pos + (up * 0.45f).ToDouble(), -up, 0.45f + fallStep + 0.06f, out var groundHit)
            && Vector3.Dot(groundHit.Normal, up) > 0.55f)
        {
            pos += (up * (0.45f - groundHit.Distance)).ToDouble();
            move.Velocity = -up * state.FlailDropSpeed + wallNormal * 0.8f;
            ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.55f, landed: true);
            return true;
        }
        pos -= (up * fallStep).ToDouble();
        move.Velocity = -up * state.FlailDropSpeed + wallNormal * 0.4f;

        // After human visuomotor reflex latency (~0.18s), probe for an emergency catchable hold!
        if (state.SlipStateTimer >= 0.18f && state.SlipStateTimer <= 0.52f)
        {
            Vector3D<double> torso = pos + (up * 0.95f).ToDouble();
            var catchHold = ProbeFeatureHold(0, torso + (up * 0.55f - right * 0.20f).ToDouble(), torso, into, -right, right, up, in state);
            if (!catchHold.Valid)
                catchHold = ProbeFeatureHold(1, torso + (up * 0.55f + right * 0.20f).ToDouble(), torso, into, right, right, up, in state);

            if (catchHold.Valid)
            {
                state.FlailReachTargetWorld = catchHold.WorldPoint;
                bool skillSave = _climbs.CheckClimbSkill(entity, catchHold.Anchor, maneuverPenalty: 22);
                var shock = GripStabilitySolver.EvaluateDynamicCatchShock(
                    state.FlailDropSpeed, massKg, gravity, catchHold.Kind, freeHands, state.GripStamina, skillSave);

                if (shock.HandStrainDamage > 0.5f)
                {
                    WoundWork.Hurt(entity, "bruise", Limb.ArmL, shock.HandStrainDamage * 0.55f);
                    WoundWork.Hurt(entity, "bruise", Limb.ArmR, shock.HandStrainDamage * 0.55f);
                }
                state.GripStamina = MathF.Max(0f, state.GripStamina - shock.StaminaShockCost);

                if (shock.Caught)
                {
                    state.HandL = catchHold;
                    state.HandR = catchHold;
                    state.HandR.WorldPoint += (right * 0.24f).ToDouble();
                    state.SlipState = ClimbSlipState.ShockCatch;
                    state.SlipStateTimer = 0f;
                    state.FlailDropSpeed = 0f;
                    move.Velocity = Vector3.Zero;
                    return false;
                }
                else
                {
                    // Shock load ripped fingers open or drop was physically impossible to arrest -> full fall!
                    move.Velocity = wallNormal * 1.2f - up * (state.FlailDropSpeed * 0.85f);
                    ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.65f, landed: false);
                    return true;
                }
            }
        }

        if (state.SlipStateTimer > 0.52f)
        {
            move.Velocity = wallNormal * 1.1f - up * state.FlailDropSpeed;
            ReleaseScramble(ref move, ref state, ref pos, wallNormal, cooldown: 0.65f, landed: false);
            return true;
        }
        return false;
    }

    private void ApplyState(Entity entity, in ScrambleStateComponent state)
    {
        if (entity.Has<ScrambleStateComponent>()) entity.Get<ScrambleStateComponent>() = state;
        else AddComponent(entity, state);
    }
}
