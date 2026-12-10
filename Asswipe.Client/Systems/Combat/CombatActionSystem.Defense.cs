using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Automatic defence and strike contact.
///
/// <para><b>Auto-defence</b> (<see cref="CombatActionComponent.AutoDefend"/>). A character that is not attacking and sees a
/// blow coming (an opponent in front, within that move's reach, winding up or striking at it) reacts after
/// <see cref="CombatActionComponent.DefendReaction"/> (at its agility) with one of four answers, picked by the blow:
/// against a punch the nearer arm moves into its path (<see cref="AutoDefense.Intercept"/>) or the head and chest slip
/// off the line (<see cref="AutoDefense.Slip"/>); against a kick the knee comes up across it (<see cref="AutoDefense.Check"/>)
/// or the upper body leans back out of reach (<see cref="AutoDefense.LeanBack"/>). The intercept and the check are blocks:
/// the guard comes up with them and counts once it is up, as with the block button, and the limb really is in the way
/// (the strike's sweep meets it). The slip and the lean move the body's colliders off the line, so the blow can miss.
/// DefenseAnimationSystem poses all four. The block button still guards by hand, and a press of attack cancels the
/// defence into a counter.</para>
///
/// <para><b>Contact.</b> When a fist or foot lands, where it met the target is kept (in the target's frame, so it moves with
/// it) until the move ends. AttackAnimationSystem stops the limb there plus <see cref="FollowThroughDepth"/>, so at close
/// range the strike lands on the body and drives a little into it instead of reaching through it.</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>How far past the point of contact a strike drives (m).</summary>
    public float FollowThroughDepth = 0.07f;
    /// <summary>Auto-defence spring (Hz at agility 1001) and damping.</summary>
    public float DefendFrequency = 7f;
    public float DefendDamping = 0.9f;
    /// <summary>Share of punches met with an intercept (the rest slip); of kicks met with a check (the rest lean back).</summary>
    public float InterceptChance = 0.6f;
    public float CheckChance = 0.6f;

    private readonly Random _defendRandom = new(4321);

    private readonly record struct Contact(Entity Target, Vector3 Local, Vector3 Direction);
    private readonly Dictionary<Entity, Contact> _contacts = new();

    /// <summary>Last auto-defence picked (tests, debug): what, and against whom.</summary>
    public (AutoDefense Defense, Entity From) LastDefense { get; private set; }

    /// <summary>Where the current strike met its target (world), and the strike's direction; false when it has not landed.</summary>
    public bool TryContact(Entity attacker, out Vector3D<double> point, out Vector3 direction)
    {
        point = default; direction = default;
        if (!_contacts.TryGetValue(attacker, out var c) || !SkeletonHierarchy.IsAlive(c.Target) || !c.Target.Has<TransformComponent>()) return false;
        if (!attacker.Has<CombatActionComponent>() || attacker.Get<CombatActionComponent>().State is not (CombatActionState.Active or CombatActionState.Recovery))
            return false;
        var t = c.Target.Get<TransformComponent>();
        point = t.Position + Vector3.Transform(c.Local, t.Rotation).ToDouble();
        direction = c.Direction;
        return true;
    }

    private static bool Guarding(Entity target) =>
        target.Has<CombatActionComponent>() && target.Get<CombatActionComponent>().Blocking;

    /// <summary>
    /// Keeps where a strike met its target: the front of what it hit on the line the fist (or foot) travels, found by a
    /// thin cast along the strike from behind the tip (the sweep's own hit point can be anywhere along the forearm).
    /// </summary>
    private void RecordContact(Entity attacker, in CharacterRayHit hit, Vector3D<double> tip, Vector3 direction)
    {
        Entity target = hit.Target;
        Vector3D<double> point = hit.Point;
        var origin = tip - (direction * 0.5f).ToDouble();
        if (_damage.Raycast(origin, direction, 1.0f, out var surface, attacker, 0.04f, Guarding(target) ? null : IsBody) && surface.Target == target)
            point = surface.Point;
        RecordContact(attacker, target, point, direction);
    }

    private void RecordContact(Entity attacker, Entity target, Vector3D<double> point, Vector3 direction)
    {
        if (!target.Has<TransformComponent>()) return;
        var t = target.Get<TransformComponent>();
        Vector3 local = Vector3.Transform((point - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        _contacts[attacker] = new Contact(target, local, direction);
        if (_contacts.Count > 256) _contacts.Clear();
    }

    private void ClearContact(Entity e) => _contacts.Remove(e);

    // =========================================================================================================
    // Auto-defence
    // =========================================================================================================

    /// <summary>The blow coming at <paramref name="e"/> soonest: the attacker, its move and where the limb comes from.</summary>
    private bool IncomingBlow(Entity e, out Entity attacker, out AttackDefinition? move, out CombatWeaponPrototype? weapon)
        => IncomingBlow(e, out attacker, out move, out weapon, out _);

    private bool IncomingBlow(Entity e, out Entity attacker, out AttackDefinition? move, out CombatWeaponPrototype? weapon, out float timeLeft)
    {
        attacker = Entity.Null; move = null; weapon = null; timeLeft = 0f;
        var me = e.Get<TransformComponent>();
        Vector3 up = Up(me);
        float bestTime = float.MaxValue;
        foreach (var o in _entities)
        {
            if (o == e || !SkeletonHierarchy.IsAlive(o) || !o.Has<CombatActionComponent>() || !o.Has<TransformComponent>()) continue;
            ref readonly var oa = ref o.Get<CombatActionComponent>();
            if (oa.State is not (CombatActionState.Windup or CombatActionState.Active)) continue;
            if (Disabled(o)) continue;
            var w = CurrentWeapon(o);
            var atk = CurrentAttack(w, oa);
            if (w == null || atk == null || w.IsRanged) continue;
            var ot = o.Get<TransformComponent>();
            Vector3 to = (me.Position - ot.Position).ToFloat();
            to -= up * Vector3.Dot(to, up);
            float d = to.Length();
            float reach = MathF.Max(atk.HasRange ? atk.MaxRange : 0f, w.Reach + 0.25f) + atk.Lunge + 0.3f;
            if (d < 1e-3f || d > reach) continue;
            // It must be coming at us: we are in front of the attacker.
            if (Vector3.Dot(to / d, Facing(ot)) < MathF.Cos(70f * MathF.PI / 180f)) continue;
            // Seconds until the blow is out (the windup left, at the attacker's speed).
            float left = oa.State == CombatActionState.Windup ? (oa.StateLength - oa.StateTime) / MathF.Max(0.1f, oa.Speed) : 0f;
            if (left < bestTime) { bestTime = left; attacker = o; move = atk; weapon = w; }
        }
        timeLeft = bestTime;
        return attacker != Entity.Null;
    }

    private static bool IsKick(AttackDefinition atk) => atk.Limb is AttackLimb.FootL or AttackLimb.FootR or AttackLimb.KneeL or AttackLimb.KneeR;

    /// <summary>
    /// Runs the auto-defence for one character (before its guard is worked out). <paramref name="free"/>: not attacking
    /// and able to act.
    /// </summary>
    /// <summary>How much longer a knee check takes to come up than a forearm, and an evasion than the guard.</summary>
    public float CheckRaiseScale = 1.3f;
    public float EvadeTimeShare = 0.55f;
    /// <summary>Last block decision (tests, debug): could it block, could it evade, seconds left, seconds the block needs.</summary>
    public (bool CanBlock, bool CanEvade, float Remaining, float BlockTime) LastBlockDecision { get; private set; }

    private void StepDefense(Entity e, ref CombatActionComponent a, float dt, float speed, bool free, bool manualBlock)
    {
        a.SignalAge += dt;
        if (a.SignalFrom != Entity.Null && a.SignalAge > a.SignalEta + 0.6f) a.SignalFrom = Entity.Null;
        Entity attacker = Entity.Null;
        AttackDefinition? atk = null;
        float timeLeft = 0f;
        bool threat = a.AutoDefend && IncomingBlow(e, out attacker, out atk, out _, out timeLeft);
        if (!threat || !free || manualBlock)
        {
            a.DefendTimer = -1f;
            if (!free || manualBlock || (a.Defense != AutoDefense.None && !threat)) ReleaseDefense(ref a, dt, speed);
            return;
        }

        if (a.Defense == AutoDefense.None || a.DefendFrom != attacker)
        {
            if (a.DefendTimer < 0f) a.DefendTimer = a.DefendReaction / MathF.Max(0.1f, speed);
            a.DefendTimer -= dt;
            if (a.DefendTimer > 0f) { ReleaseDefense(ref a, dt, speed); return; }
            a.DefendTimer = -1f;
            a.DefendFrom = attacker;
            bool kick = IsKick(atk!);
            float roll = _defendRandom.NextSingle();
            // Can it get there in time? The attack signal says how long until the blow lands; raising the arm (or the knee,
            // against a kick) into its path takes the guard's raise time at this fighter's agility, slower for a hurt limb.
            // An evasion is a quicker reflex of the whole body. Too late for either and the blow lands.
            float remaining = a.SignalFrom == attacker ? a.SignalEta - a.SignalAge : timeLeft + 0.05f / MathF.Max(0.1f, speed);
            var guardWeapon = DefenderGuard(e);
            float raise = (guardWeapon?.GuardRaiseTime ?? 0.16f) / MathF.Max(0.1f, speed);
            Limb blockLimb = kick ? (a.DefendSide >= 0f ? Limb.LegL : Limb.LegR) : (a.DefendSide >= 0f ? Limb.ArmL : Limb.ArmR);
            float limb = MathF.Max(0.25f, LimbConditionComponent.StrengthOf(e, blockLimb));
            float blockTime = raise * (kick ? CheckRaiseScale : 1f) / limb;
            float evadeTime = raise * EvadeTimeShare / MathF.Max(0.3f, LimbConditionComponent.StrengthOf(e, Limb.LegL) * 0.5f + LimbConditionComponent.StrengthOf(e, Limb.LegR) * 0.5f);
            bool canBlock = remaining >= blockTime, canEvade = remaining >= evadeTime;
            AutoDefense block = kick ? AutoDefense.Check : AutoDefense.Intercept;
            // A hook (from the side) is leaned away from; a straight punch is slipped.
            AutoDefense evade = kick ? AutoDefense.LeanBack : atk!.Direction == MoveDirection.Side ? AutoDefense.LeanBack : AutoDefense.Slip;
            float prefer = kick ? CheckChance : InterceptChance;
            a.Defense = canBlock && (roll < prefer || !canEvade) ? block : canEvade ? evade : AutoDefense.None;
            LastBlockDecision = (canBlock, canEvade, remaining, blockTime);
            LastDefense = (a.Defense, attacker);
            if (a.Defense == AutoDefense.None)
            {
                // Too late: it stands and takes it (the timer keeps it from trying again for this blow).
                a.DefendFrom = attacker;
                a.DefendTimer = 10f;
                return;
            }
        }

        // The blow's line: from the striking limb's root (shoulder or hip) toward us, at the move's height.
        var me = e.Get<TransformComponent>();
        var at = attacker.Get<TransformComponent>();
        Vector3 up = Up(me);
        Vector3 from = (at.Position - me.Position).ToFloat();
        Vector3 flat = from - up * Vector3.Dot(from, up);
        Vector3 toward = flat.LengthSquared() > 1e-6f ? -Vector3.Normalize(flat) : -Facing(me);
        // Which side of us it comes from: the striking limb's side of the attacker, seen from here.
        Vector3 attackerLeft = Vector3.Cross(up, Facing(at));
        float limbSide = atk!.Limb is AttackLimb.HandL or AttackLimb.FootL or AttackLimb.KneeL or AttackLimb.ElbowL ? 1f : -1f;
        Vector3 limbRoot = (at.Position - me.Position).ToFloat() + attackerLeft * (0.18f * limbSide);
        Vector3 myLeft = Vector3.Cross(up, Facing(me));
        float side = MathF.Sign(Vector3.Dot(limbRoot, myLeft));
        if (side == 0f) side = 1f;
        float height = IsKick(atk) ? 0.75f : HeightOf(atk.Height) + 0.25f;
        Vector3 ahead = Vector3.Normalize(flat.LengthSquared() > 1e-6f ? flat : Facing(me));
        // About a forearm's length in front of us, on the line between the limb and our head (or chest).
        a.DefendPoint = (me.Position.ToFloat() + up * height) + ahead * 0.38f + myLeft * (side * 0.08f);
        // Better: on the line the blow will actually travel (its limb from the shoulder or hip to the strike pose's fist or
        // foot), where it passes a forearm's length in front of us.
        if (_attackAnim.TryStrikeLimb(attacker, atk, 1f, out var root, out var tip))
        {
            Vector3 r0 = root.ToFloat(), r1 = tip.ToFloat();
            Vector3 seg = r1 - r0;
            Vector3 guardSpot = me.Position.ToFloat() + up * (height - 0.1f) + ahead * 0.3f;
            float len2 = seg.LengthSquared();
            float u = len2 > 1e-6f ? Math.Clamp(Vector3.Dot(guardSpot - r0, seg) / len2, 0.3f, 1f) : 1f;
            a.DefendPoint = r0 + seg * u;
        }
        a.DefendDirection = toward;
        // Slip away from the side the blow comes from; intercept and check with the limb on that side.
        a.DefendSide = a.Defense == AutoDefense.Slip ? -side : side;
        // An evasion waits for the blow to commit: slipping early only lets the attacker re-aim during its windup.
        if (a.Defense is AutoDefense.Slip or AutoDefense.LeanBack && timeLeft > EvadeLead / MathF.Max(0.1f, speed)) return;
        float w0 = a.DefendWeight;
        // The evasions are a reflex of the whole body and come in quicker than a limb set into the blow's path.
        float freq = DefendFrequency * speed * (a.Defense is AutoDefense.Slip or AutoDefense.LeanBack ? EvadeQuickness : 1f);
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, 1f, freq, DefendDamping, dt);
        a.DefendWeight = Math.Clamp(a.DefendWeight, 0f, 1.1f);
        // The evasions take a step with them: sideways off the line with the slip, back out of reach with the lean.
        float gained = MathF.Max(0f, MathF.Min(a.DefendWeight, 1f) - MathF.Min(w0, 1f));
        if (gained > 0f && a.Defense is AutoDefense.Slip or AutoDefense.LeanBack)
        {
            // Away from a kick it takes a real step back: the legs are in its path, not just the head.
            Vector3 step = a.Defense == AutoDefense.Slip ? myLeft * a.DefendSide * SlipStep : toward * (IsKick(atk) ? KickStepBack : LeanBackStep);
            ref var t = ref e.Get<TransformComponent>();
            t.Position += (step * gained).ToDouble();
        }
    }

    /// <summary>How far (m) the slip steps aside and the lean back steps back, over the defence coming in.</summary>
    public float SlipStep = 0.3f;
    /// <summary>How much quicker the slip and the lean come in than the intercept and the check.</summary>
    public float EvadeQuickness = 1.5f;
    public float LeanBackStep = 0.22f;
    public float KickStepBack = 0.5f;
    /// <summary>How long (s, at agility 1001) before a blow comes out the slip and the lean start.</summary>
    public float EvadeLead = 0.1f;

    private void ReleaseDefense(ref CombatActionComponent a, float dt, float speed)
    {
        if (a.Defense == AutoDefense.None) { a.DefendWeight = 0f; a.DefendVelocity = 0f; return; }
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, 0f, DefendFrequency * 0.7f * speed, 1f, dt);
        if (a.DefendWeight <= 0.01f && MathF.Abs(a.DefendVelocity) < 0.05f)
        {
            a.Defense = AutoDefense.None;
            a.DefendFrom = Entity.Null;
            a.DefendWeight = a.DefendVelocity = 0f;
        }
    }

    /// <summary>The auto-defence is a block (intercept or check) and is going in, not out.</summary>
    private static bool DefenseBlocks(in CombatActionComponent a) =>
        a.Defense is AutoDefense.Intercept or AutoDefense.Check && a.DefendFrom != Entity.Null && a.DefendTimer < 0f && a.DefendVelocity >= -0.05f;
}
