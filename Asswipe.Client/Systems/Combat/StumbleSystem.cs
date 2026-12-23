using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The ragdoll stumble: a blow to the body turns it into an active ragdoll that balances on its own legs (RagdollSystem's
/// capture-point ankle and hip strategies and SIMBICON recovery steps) and falls only if the steps can't catch it. Ahead of
/// the animated stagger. HitReactionSystem decides a blow stumbles the body (<see cref="CanStumble"/>, then
/// <see cref="StartStumble"/> and <see cref="PushStumble"/>); this watches it each frame (<see cref="StepStumble"/>): caught
/// once the centre of mass has been at rest over the feet long enough, lost when recovery is impossible, it trips, or it is
/// too weak. Every tunable is in <see cref="StumbleConfigComponent"/>.
/// </summary>
public sealed class StumbleSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;

    private Dictionary<string, Entity> _stumbleBones = new(StringComparer.Ordinal);

    public static StumbleConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StumbleConfigComponent>() ? e.Get<StumbleConfigComponent>() : new StumbleConfigComponent();

    public float LimbShare(Entity target, string bone) { var cfg = Config(target); return IsLeg(bone) ? cfg.LegHitLimbShare : IsHead(bone) ? cfg.HeadHitLimbShare : cfg.HardHitLimbShare; }

    public static bool IsLeg(string bone) =>
        bone.StartsWith("thigh", StringComparison.Ordinal) || bone.StartsWith("shin", StringComparison.Ordinal) || bone.StartsWith("foot", StringComparison.Ordinal) || bone.StartsWith("toe", StringComparison.Ordinal);
    /// <summary>Blows that sent the body stumbling on its legs (tests, debug).</summary>
    public int HitStumbles { get; private set; }


    /// <summary>
    /// Knockback is momentum: the blow's impulse (N·s, from the striking and struck masses, CombatActionSystem's contact
    /// model) over the whole body's mass (kg) is how fast it sets the body moving (m/s). Big mass into small mass moves it;
    /// a jab into a heavy body barely does. Capped at <see cref="MaxKnockbackSpeed"/> only as a guard against bad data.
    /// </summary>
    public float KnockbackSpeed(Entity target, float impulse)
    {
        var cfg = Config(target);
        float mass = _ragdolls.TotalMassOf(target);
        if (mass <= 1f) mass = 75f;
        return Math.Clamp(impulse / mass, 0f, cfg.MaxKnockbackSpeed);
    }

    /// <summary>The Capture Point a standing body can still hold with its ankles and hips (m from over its feet): a blow that
    /// moves it less than this is taken on the spot (a flinch), no step.</summary>

    /// <summary>
    /// Whether a blow moves the body far enough to need a step: its knockback speed puts the Capture Point
    /// (Pratt &amp; Goswami Eq. 10: v·√(z0/g), at standing centre-of-mass height) past <see cref="FootingReach"/>.
    /// </summary>
    public bool NeedsStep(Entity target, float impulse) => KnockbackSpeed(target, impulse) * MathF.Sqrt(1f / 9.81f) > Config(target).FootingReach;

    /// <summary>The last stumble push (carried velocity, knockback speed, impulse) for tests and debugging.</summary>
    public (Vector3 Carried, float Speed, float Impulse) LastPush { get; private set; }

    public void PushStumble(Entity target, in CharacterHitEvent hit, float severity)
    {
        Vector3 dir = Upright.Level(hit.Direction, CombatMovementSystem.UpOf(target));
        if (dir.LengthSquared() < 1e-6f) return;
        dir = Vector3.Normalize(dir);
        float speed = KnockbackSpeed(target, hit.Impulse);
        Vector3 carried = target.Has<CombatMovementComponent>() ? target.Get<CombatMovementComponent>().Velocity : Vector3.Zero;
        LastPush = (carried, speed, hit.Impulse);
        _ragdolls.QueueVelocity(target, carried + dir * speed);
        if (target.Has<HitReactionComponent>()) target.Get<HitReactionComponent>().StumbleDirection = dir;
    }


    public static bool IsHead(string bone) => bone is "head" or "neck" || bone.StartsWith("jaw", StringComparison.Ordinal);


    /// <summary>
    /// The ragdoll stumble: a knockdown-level blow turns the body into an active ragdoll that balances on its own legs
    /// (RagdollSystem's capture-point ankle and hip strategies and SIMBICON recovery steps) and falls only if the steps
    /// can't catch it. Ahead of the animated stagger; off, the stagger takes these blows instead.
    /// </summary>
    /// <summary>Share of the blow's limb spin while stumbling (a full spin throws the legs off their steps).</summary>
    /// <summary>Muscle and pelvis upright servo (Balance) at the start, scaled by legs × motor gain.</summary>
    /// <summary>Caught: the centre of mass at rest over the feet this long (s; CapturePointStepSystem), and not before this
    /// long into the stumble.</summary>
    /// <summary>Recovery to the animated stance: feet on the floor, no pain, and the CoM slower than this (m/s) for this long (s).</summary>
    /// <summary>The bodies have this long (s) to appear after the blow before the stumble is called off.</summary>
    /// <summary>Blend from the ragdoll back to animation once it has caught itself (s).</summary>
    /// <summary>The arms' catch pose (falling) is full at this trunk lean (degrees).</summary>

    /// <summary>Stumbles that ended on the feet, and ones that ended on the floor (tests, debug).</summary>
    public int StumblesCaught { get; private set; }
    public int StumblesLost { get; private set; }
    /// <summary>Why the last stumble ended on the floor (tests, debug).</summary>
    public string LastStumbleLoss { get; private set; } = "";

    /// <summary>Whether a blow can send the body into the ragdoll stumble: on its feet, awake and strong enough, the floor
    /// under it, and a knockdown its force earned (a forced one: a sweep, a scripted fall, or a launch, goes straight down).</summary>
    /// <summary>Why the last stumble was refused (debug).</summary>
    public string LastStumbleRefusal { get; private set; } = "";

    public bool CanStumble(Entity target, in CharacterHitEvent hit, in HitReactionDecision decision, out float strength, out float hipHeight)
    {
        var cfg = Config(target);
        strength = 0f; hipHeight = 0f;
        if (!cfg.Stumble || (hit.Flags & (HitFlags.Lethal | HitFlags.Contact)) != 0) { LastStumbleRefusal = "off, lethal or a limb contact"; return false; }
        if (!target.Has<HitReactionComponent>() || !target.Has<RagdollComponent>()) { LastStumbleRefusal = "no ragdoll"; return false; }
        var rc = target.Get<HitReactionComponent>();
        if (rc.KnockedDown || rc.Stumbling || rc.Dead || rc.Dying) { LastStumbleRefusal = "already down or stumbling"; return false; }
        if (target.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) { LastStumbleRefusal = "already a ragdoll"; return false; }
        if (target.Has<CombatMovementComponent>())
        {
            var move = target.Get<CombatMovementComponent>();
            if (!move.Grounded || move.GettingUp || move.Mode == MovementMode.Disabled) { LastStumbleRefusal = "not on its feet"; return false; }
        }
        if (target.Has<KnockoutComponent>() && target.Get<KnockoutComponent>().State is KnockoutState.Falling or KnockoutState.Out) { LastStumbleRefusal = "knocked out"; return false; }
        strength = LimbConditionComponent.GainOf(target);
        if (target.Has<LimbConditionComponent>()) strength *= target.Get<LimbConditionComponent>().StandingLegs;
        strength *= RagdollComponent.ConsciousFactor(target.Get<RagdollComponent>().Consciousness);
        // Just over the knockdown line it has a real chance; near a launch the legs have little to fight with.
        float margin = Math.Clamp((decision.EffectiveImpulse - rc.KnockdownThreshold) / MathF.Max(1f, rc.LaunchThreshold - rc.KnockdownThreshold), 0f, 1f);
        // There is no knockdown tier any more: a blow that used to floor the body is a hard stumble. A launch, or a blow over the
        // launch line, is the hardest (the legs have almost nothing to fight with); a Knockdown flag is at least half way.
        if ((hit.Flags & HitFlags.Launch) != 0 || decision.EffectiveImpulse >= rc.LaunchThreshold) margin = 1f;
        else if ((hit.Flags & HitFlags.Knockdown) != 0) margin = MathF.Max(margin, 0.5f);
        // The muscles fight just as hard after a big blow (the push it gave is what makes it harder to catch); a body too
        // weak to fight at all (legs, pain, shock) goes straight down.
        if (strength * (1f - 0.5f * margin) < 0.3f) { LastStumbleRefusal = "too weak"; return false; }
        // The harder the blow, the less the legs have to catch it with (a hard stumble is harder to hold).
        strength *= 1f - cfg.HardStumbleWeakening * margin;
        // The bodies are only built in the physics step: measure the hips on the skeleton (it is still where the bodies start).
        _stumbleBones = SkeletonHierarchy.BoneMap(target);
        if (!_stumbleBones.TryGetValue("hips", out var hipsBone)) { LastStumbleRefusal = "no hips bone"; return false; }
        Vector3 hips = SkeletonHierarchy.ComputeWorldMatrix(hipsBone).GetTranslation().ToFloat();
        hipHeight = HeightOverFloor(target, hips, out bool found);
        if (!found) { LastStumbleRefusal = "in the air"; return false; } // in the air: nothing to stand on
        return true;
    }

    /// <summary>Starts the stumble on a body <see cref="KnockDown"/> has just made an active ragdoll: muscle, the upright
    /// servo and the standing assist back on, so its legs balance it (RagdollSystem) while the blow's push moves it.</summary>
    public void StartStumble(Entity target, in HitReactionDecision decision, float strength, float hipHeight)
    {
        var cfg = Config(target);
        if (!target.Has<HitReactionComponent>() || !target.Has<RagdollComponent>()) return;
        ref var reaction = ref target.Get<HitReactionComponent>();
        reaction.Stumbling = true;
        reaction.StumbleTime = 0f;
        reaction.StumbleSeverity = 0f;
        reaction.StumbleFallMuscle = decision.Muscle;
        reaction.StumbleHipHeight = hipHeight;
        ref var ragdoll = ref target.Get<RagdollComponent>();
        ragdoll.Muscle = MathF.Max(decision.Muscle, cfg.StumbleMuscle * strength);
        ragdoll.Balance = cfg.StumbleBalance * strength;
        // No hand of god: the joint servos, the pelvis upright servo and the legs' catch steps hold it up.
        ragdoll.PoseMatch = 0f;
        StartBalance(target);
        Stumbles++;
    }

    /// <summary>Stumbles started (tests, debug).</summary>
    public int Stumbles { get; private set; }

    /// <summary>How high above the floor someone's hips are (m).</summary>
    public float HeightOverFloor(Entity who, Vector3 hips, out bool found)
    {
        found = Core.WorldQuery.RaycastWorld(hips, -CombatMovementSystem.UpOf(who), 2.5f, out var hit);
        return found ? hit.Distance : 1f;
    }

    /// <summary>The active-ragdoll balance components, added if missing, and switched on for a new stumble.</summary>
    private void StartBalance(Entity target)
    {
        if (!target.Has<ActiveRagdollRigComponent>()) AddComponent(target, ActiveRagdollRigComponent.Create());
        if (!target.Has<BalanceMetricsComponent>()) AddComponent(target, new BalanceMetricsComponent());
        if (!target.Has<ArmGrabStateComponent>()) AddComponent(target, new ArmGrabStateComponent());
        if (!target.Has<PainStateComponent>()) AddComponent(target, new PainStateComponent { ClutchingPart = "" });
        ref var rig = ref target.Get<ActiveRagdollRigComponent>();
        if (rig.Has == null) rig = ActiveRagdollRigComponent.Create();
        rig.Balancing = true;
        rig.ForceScale = 1f;
        rig.UprightScale = 1f;
        rig.LegLength = 0f; // measured again on the first step it has bodies
        ref var m = ref target.Get<BalanceMetricsComponent>();
        m = new BalanceMetricsComponent { IsRecoverable = true, Strategy = BalanceStrategy.Posture };
    }

    private static void EndBalance(Entity target)
    {
        if (target.Has<ActiveRagdollRigComponent>()) target.Get<ActiveRagdollRigComponent>().Balancing = false;
    }

    /// <summary>
    /// One frame of the stumble. The balance systems (ImpactCompliance, CapturePointStep, ArmSelfPreservation,
    /// FallAndRecoveryState) do the work in Physics; this watches them: it has caught itself once the centre of mass has been
    /// at rest over its feet for <see cref="StumbleRestSeconds"/>, and it goes down when recovery is impossible
    /// (<see cref="BalanceMetricsComponent.IsRecoverable"/>), it trips on something low, or it is too weak to fight. No step
    /// limit and no time limit. Returns true while it is still stumbling or once it has caught itself (and is back on
    /// animation).
    /// </summary>
    public bool StepStumble(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        var cfg = Config(entity);
        reaction.StumbleTime += dt;
        float t = reaction.StumbleTime;
        bool bound = entity.Has<ActiveRagdollRigComponent>() && entity.Get<ActiveRagdollRigComponent>().Bound && entity.Has<BalanceMetricsComponent>();
        if (!bound || !_ragdolls.TryGetDynamicBody(entity, "hips", out _, out var hips))
        {
            // The bodies come in with the next physics step.
            if (t < cfg.StumbleBodyGrace) return true;
            LastStumbleLoss = "no bodies";
            EndBalance(entity);
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }
        var m = entity.Get<BalanceMetricsComponent>();

        // Tripping: a foot going back into something low (a crate, a step, a body) catches on it while the rest of the
        // body keeps going, and it goes over. A wall (something as high as the hips) it just backs into.
        if (TripOver(entity, ref reaction, hips))
        {
            LastStumbleLoss = "tripped";
            EndBalance(entity);
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }

        // Worn down by pain: it gives out, however well it is balanced.
        bool givenOut = entity.Has<NerveComponent>() && entity.Get<NerveComponent>().PainGivenOut;
        bool weak = givenOut || LimbConditionComponent.GainOf(entity) * RagdollComponent.ConsciousFactor(ragdoll.Consciousness) < 0.25f;
        if (!m.IsRecoverable || m.Strategy == BalanceStrategy.Collapsed || weak || !entity.Get<ActiveRagdollRigComponent>().Balancing)
        {
            LastStumbleLoss = weak ? "too weak" : $"collapsed: hips {m.PelvisHeightRatio:0.00} of standing, lean {m.PelvisTiltAngle:0}°, capture point {m.CaptureDistance:0.00} m out";
            EndBalance(entity);
            LoseStumble(ref reaction, ref ragdoll);
            return false;
        }

        bool outCold = entity.Has<NerveComponent>() && entity.Get<NerveComponent>().Unconscious;
        bool hurt = entity.Has<NerveComponent>() && entity.Get<NerveComponent>().InPain;
        // Both feet on the floor, not mid-step, not in pain or out, and the centre of mass slow enough: it stops fighting the
        // push and blends back to its idle/combat stance (ExitRagdoll's animation drive), wherever the CoM is over the feet.
        float horizontal = Upright.Level(m.CoMVelocity, CombatMovementSystem.UpOf(entity)).Length();
        bool settled = m.Left.Contact && m.Right.Contact && m.ActiveSwingFoot == SwingFoot.None && horizontal < cfg.RecoverSpeed;
        reaction.RecoverTime = settled && !hurt && !outCold ? reaction.RecoverTime + dt : 0f;
        if (!outCold && !hurt && t >= cfg.StumbleMinSeconds && (m.RestTime >= cfg.StumbleRestSeconds || reaction.RecoverTime >= cfg.RecoverHoldSeconds))
        {
            // Caught itself: back on its feet and on animation from where the body is.
            StumblesCaught++;
            EndBalance(entity);
            reaction.Stumbling = false;
            reaction.KnockedDown = false;
            reaction.HeldDown = false;
            reaction.StillTime = 0f;
            ragdoll.Muscle = reaction.RestoreMuscle; ragdoll.Balance = reaction.RestoreBalance; ragdoll.PoseMatch = reaction.RestorePoseMatch;
            if (entity.Has<TransformComponent>())
            {
                ref var transform = ref entity.Get<TransformComponent>();
                Vector3 up = CombatMovementSystem.UpOf(entity), over = hips - transform.Position.ToFloat();
                transform.Position += (over - up * Vector3.Dot(over, up)).ToDouble();
                if (!entity.Has<TransformDirtyComponent>()) AddComponent(entity, new TransformDirtyComponent());
            }
            _ragdolls.ExitRagdoll(entity, cfg.StumbleRecoverySeconds);
            return true;
        }
        return true;
    }

    /// <summary>Tripping: how far ahead of a foot (m, along the way the body moves) something catches it, at what height over
    /// the foot the ray runs, how fast the hips must be moving (m/s), and the shove the upper body gets over it (m/s).</summary>
    /// <summary>Trips so far (tests, debug).</summary>
    public int Trips { get; private set; }

    private bool TripOver(Entity entity, ref HitReactionComponent reaction, Vector3 hips)
    {
        var cfg = Config(entity);
        if (!_ragdolls.TryGetBodyVelocity(entity, "hips", out var v)) return false;
        Vector3 up = CombatMovementSystem.UpOf(entity), dir = Upright.Level(v, up);
        float speed = dir.Length();
        if (speed < cfg.TripMinSpeed) return false;
        dir /= speed;
        foreach (var foot in FeetBones)
        {
            if (!_ragdolls.TryGetDynamicBody(entity, foot, out _, out var at)) continue;
            Vector3 from = at + up * cfg.TripHeight;
            if (!Core.WorldQuery.RaycastWorld(from, dir, cfg.TripReach, out var low)) continue;
            if (MathF.Abs(Vector3.Dot(low.Normal, up)) > 0.6f) continue; // a slope or a step's top, not something in the way
            // Something as high as the hips is a wall: it backs into it, it doesn't go over it.
            Vector3 high = at + up * (Vector3.Dot(hips - at, up) + 0.1f);
            if (Core.WorldQuery.RaycastWorld(high, dir, cfg.TripReach + 0.4f, out _)) continue;
            Trips++;
            reaction.Tripped = true;
            reaction.TripTime = 0f;
            reaction.StumbleDirection = dir;
            // The foot stops against it; the rest of the body carries on and goes over.
            _ragdolls.TryGetBodyVelocity(entity, foot, out var fv);
            _ragdolls.AddBodyVelocity(entity, foot, -Upright.Level(fv, up), Vector3.Zero);
            Vector3 shove = dir * cfg.TripTopple;
            _ragdolls.AddBodyVelocity(entity, "chest", shove, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "head", shove, Vector3.Zero);
            _ragdolls.AddBodyVelocity(entity, "spine", shove * 0.6f, Vector3.Zero);
            return true;
        }
        return false;
    }

    private static readonly string[] FeetBones = { "foot.L", "foot.R" };
    public static readonly string[] StumbleBodies = { "hips", "spine", "chest", "neck", "head", "thigh.L", "thigh.R", "upper_arm.L", "upper_arm.R" };

    private void LoseStumble(ref HitReactionComponent reaction, ref RagdollComponent ragdoll)
    {
        StumblesLost++;
        reaction.Falling = true;
        reaction.TripTime = 0f;
        reaction.Stumbling = false;
        reaction.StillTime = 0f;
        ragdoll.Muscle = reaction.StumbleFallMuscle;
        ragdoll.Balance = 0f;
        ragdoll.PoseMatch = 0f;
    }
}
