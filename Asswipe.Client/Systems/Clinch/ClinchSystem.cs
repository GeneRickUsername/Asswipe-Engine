using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Grappling (<see cref="ClinchComponent"/>). Nobody locks up by standing close: a fighter grabs.
/// <list type="bullet">
/// <item><b>Grab.</b> A free hand reaches for the nearest socket on the opponent, its weapon wrist before the rest. When it
/// gets there an opposed roll (<see cref="RollKind.Grapple"/>) decides: the hand takes hold (GripSystem) or the grab has
/// missed and leaves the fighter out of guard. A second press takes the other hand, or lets go when none is free.</item>
/// <item><b>Break free.</b> A grab with back held lets go and tries to tear loose of whoever holds the fighter.</item>
/// <item><b>The clinch.</b> While any grip joins two fighters they stand offset to the side and bladed, with less room
/// between them, and their weapon's clinch moves are offered beside the usual ones.</item>
/// </list>
/// Works beside a bind and while out of guard: only the hand that reaches is busy. Runs after the movement (-70) and before
/// the combat actions (-65).
/// </summary>
public sealed class ClinchSystem : EntitySystem
{
    [Dependency] private GripSystem _grips = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private CombatTargetSystem _targets = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -68;

    /// <summary>Off: every grip is let go and none is taken.</summary>
    public bool Enabled { get; set; } = true;

    private static readonly QueryDescription Fighters = new QueryDescription().WithAll<ClinchComponent, CombatActionComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _fighters = new();
    private readonly Dictionary<Entity, float> _resting = new();
    private readonly List<Entity> _expiredRest = new();

    /// <summary>Last grab that took or missed, and its margin (tests, debug).</summary>
    public (Entity Holder, Entity Held, string Socket, bool Took, int Margin)? LastGrab { get; private set; }

    public static bool InClinch(Entity e) => SkeletonHierarchy.IsAlive(e) && e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().ClinchWith != Entity.Null;

    /// <summary>No grab, and no try to break free, for this long.</summary>
    public void Rest(Entity e, float seconds) => _resting[e] = MathF.Max(seconds, _resting.GetValueOrDefault(e));

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        float dt = MathF.Min(deltaTime, 0.05f);
        _fighters.Clear();
        Core.World.Query(in Fighters, (Entity e) => _fighters.Add(e));
        _expiredRest.Clear();
        foreach (var k in _resting.Keys) _expiredRest.Add(k);
        for (int i = 0; i < _expiredRest.Count; i++)
        {
            var k = _expiredRest[i];
            if ((_resting[k] -= dt) <= 0f) _resting.Remove(k);
        }
        if (!Enabled) _grips.Release(_ => true);

        foreach (var e in _fighters)
        {
            ref var a = ref e.Get<CombatActionComponent>();
            bool pressed = a.Intent.Grab;
            bool back = a.Intent.Direction == MoveDirection.Back;
            a.Intent.Grab = false;
            if (!Enabled || !CloseQuarters.Able(e)) { StopReaching(e); continue; }
            if (e.Has<GrabReachComponent>()) StepReach(e, dt);
            else if (pressed && !_resting.ContainsKey(e))
            {
                if (back) BreakFree(e);
                else Grab(e);
            }
        }
        Join();
    }

    // ------------------------------------------------------------------ grabbing

    private void Grab(Entity e)
    {
        if (!ActRules.CanAct(e, ActKind.Guard) || HandReachSystem.Busy(e)) return;
        // Whoever it is already up against, else the nearest in front.
        Entity target = e.Get<CombatActionComponent>().ClinchWith;
        if (target == Entity.Null && e.Has<BindComponent>()) target = e.Get<BindComponent>().Opponent;
        if (target == Entity.Null) _targets.NearestOpponent(e, out target);
        bool canHold = target != Entity.Null && target.Has<ClinchComponent>() && CloseQuarters.Able(target);
        if (canHold && Choose(e, target, out var hand, out var socket)) AddComponent(e, new GrabReachComponent { Hand = hand, Target = target, Socket = socket });
        else _grips.Release(g => g.Holder == e);
    }

    /// <summary>The free hand and the socket nearest each other, within the arm's reach.</summary>
    private bool Choose(Entity e, Entity target, out Entity hand, out ClinchSocket socket)
    {
        hand = Entity.Null; socket = null!;
        var c = e.Get<ClinchComponent>();
        var weapon = new WeaponView(target).Held;
        float best = float.MaxValue;
        foreach (var h in HandsSystem.All(e))
        {
            if (!HandsSystem.Free(h) || !CombatRules.LimbFree(e, FreeLimbStrikeSystem.HandLimb(h)) || Swinging(e, h)) continue;
            if (!CloseQuarters.TryArm(e, h.Get<HandComponent>().Left, out var shoulder, out var at, out float arm)) continue;
            foreach (var s in target.Get<ClinchComponent>().Sockets)
            {
                if (_grips.Grips.Any(g => g.Holder == e && g.Held == target && g.Socket.Name == s.Name) || !GripSystem.TrySocket(target, s, out var point)) continue;
                // Allow a small step-in reach margin beyond raw arm + GripReach so fighters standing at normal bumper spacing can initiate a clinch.
                if ((float)(point - shoulder).Length > arm + c.GripReach + 0.35f) continue;
                float d = (float)(point - at).Length;
                if (weapon != Entity.Null && HandsSystem.All(target).Any(w => HandsSystem.Held(w) == weapon && s.Holds.Contains(FreeLimbStrikeSystem.HandLimb(w)))) d -= c.WeaponWristBias;
                if (d >= best) continue;
                best = d; hand = h; socket = s;
            }
        }
        return hand != Entity.Null;
    }

    /// <summary>The hand is throwing the blow that is out.</summary>
    private bool Swinging(Entity e, Entity hand)
    {
        var a = e.Get<CombatActionComponent>();
        return a.State is CombatActionState.Windup or CombatActionState.Active && CombatRules.CurrentAttack(_weaponry.CurrentWeapon(e), a) is { } move
            && CombatRules.ArmLimb(CombatRules.PhysicalLimb(e, move.Limb), hand.Get<HandComponent>().Left);
    }

    private void StepReach(Entity e, float dt)
    {
        ref var reach = ref e.Get<GrabReachComponent>();
        var (hand, target, socket) = (reach.Hand, reach.Target, reach.Socket);
        var c = e.Get<ClinchComponent>();
        reach.Time += dt * MathF.Max(0.1f, e.Get<CombatActionComponent>().Speed);
        bool wristHeld = _grips.GripsOn(e).Any(g => g.Socket.Holds.Contains(FreeLimbStrikeSystem.HandLimb(hand)));
        if (!HandsSystem.Free(hand) || wristHeld || !CloseQuarters.Able(target)) { StopReaching(e); return; }

        // Step-in close-quarters lunge while reaching so a grab initiated at bumper spacing reliably closes into socket reach!
        bool there = InReach(e, hand, target, socket);
        if (!there && e.Has<CombatMovementComponent>())
        {
            Vector3 toward = CloseQuarters.Across(e, target);
            float dist = CloseQuarters.Distance(e, target);
            if (dist > 0.36f && dist < 1.35f)
            {
                ref var mv = ref e.Get<CombatMovementComponent>();
                mv.ClinchShift = toward * MathF.Min(0.32f, dist - 0.34f);
                if (e.Has<TransformComponent>())
                    e.Get<TransformComponent>().Position += (toward * MathF.Min(1.6f * dt, MathF.Max(0f, dist - 0.36f))).ToDouble();
            }
            there = InReach(e, hand, target, socket);
        }

        if (reach.Time < c.GrabTime) return;
        if (!there && reach.Time < c.GrabTimeout) return;
        StopReaching(e);
        int margin = there ? Roll(e, hand.Get<HandComponent>().Left, target) : 0;
        bool took = margin > 0 && _grips.Take(e, hand, target, socket);
        LastGrab = (e, target, socket.Name, took, margin);
        if (took) return;
        var missed = new OutOfGuardEvent(OutOfGuardCause.MissedGrab, target);
        EventBus.Raise(e, ref missed);
    }

    /// <summary>The hand (or reaching arm shoulder-to-socket envelope) is close enough to the socket to close on it.</summary>
    public bool InReach(Entity e, Entity hand, Entity target, ClinchSocket socket)
    {
        if (!GripSystem.TrySocket(target, socket, out var at)) return false;
        var c = e.Get<ClinchComponent>();
        if ((float)(SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation() - at).Length <= c.GripReach + 0.18f)
            return true;
        // Also verify full-arm shoulder-to-socket reach so 1-frame IK lag never drops a geometrically reachable clinch grab.
        if (hand.Has<HandComponent>() && CloseQuarters.TryArm(e, hand.Get<HandComponent>().Left, out var shoulder, out _, out float armLen))
            return (float)(at - shoulder).Length <= armLen + c.GripReach + 0.14f;
        return false;
    }

    private void StopReaching(Entity e)
    {
        if (e.Has<GrabReachComponent>()) RemoveComponent<GrabReachComponent>(e);
    }

    /// <summary>Strength against strength or agility, whichever serves the one being grabbed better.</summary>
    private int Roll(Entity e, bool left, Entity target)
    {
        int mine = _weaponry.ModifiersOf(e).AttackRoll + AbilityContest.ModifierOf(e, Ability.Strength);
        if (LimbConditionComponent.StrengthOf(e, left ? Limb.ArmL : Limb.ArmR) < 0.5f) mine -= 2;
        int theirs = _weaponry.ModifiersOf(target).DefenseRoll
            + Math.Max(AbilityContest.ModifierOf(target, Ability.Strength), AbilityContest.ModifierOf(target, Ability.Agility));
        return CloseQuarters.Contest(e, target, RollKind.Grapple, mine, theirs);
    }

    private void BreakFree(Entity e)
    {
        _grips.Release(g => g.Holder == e);
        if (_grips.GripsOn(e).FirstOrDefault() is not { } grip) return;
        Rest(e, e.Get<ClinchComponent>().StruggleTime);
        var holder = grip.Holder;
        int margin = CloseQuarters.Contest(e, holder, RollKind.Grapple,
            _weaponry.ModifiersOf(e).DefenseRoll + Math.Max(AbilityContest.ModifierOf(e, Ability.Strength), AbilityContest.ModifierOf(e, Ability.Agility)),
            _weaponry.ModifiersOf(holder).AttackRoll + AbilityContest.ModifierOf(holder, Ability.Strength));
        if (margin > 0) _grips.Release(g => g.Holder == holder && g.Held == e);
    }

    // ------------------------------------------------------------------ the clinch

    /// <summary>Works out afresh who is in a clinch with whom, and how they stand in it.</summary>
    private void Join()
    {
        foreach (var e in _fighters)
        {
            ref var m = ref e.Get<CombatMovementComponent>();
            m.ClinchShift = Vector3.Zero; m.ClinchYaw = 0f;
            m.BumperScale = e.Has<GrabReachComponent>() ? e.Get<ClinchComponent>().BumperScale : 1f;
            e.Get<CombatActionComponent>().ClinchWith = Entity.Null;
        }
        foreach (var g in _grips.Grips)
        {
            if (!CloseQuarters.Able(g.Holder) || !CloseQuarters.Able(g.Held)) continue;
            Stand(g.Holder, g.Held);
            Stand(g.Held, g.Holder);
        }
    }

    /// <summary>
    /// Offset, not chest to chest: each turns so the other sits off its shoulder by LateralOffset. Done with the facing rather
    /// than by sliding the bodies: a slide measured against the line between them turns that line, and the pair would spiral.
    /// </summary>
    private static void Stand(Entity e, Entity o)
    {
        ref var a = ref e.Get<CombatActionComponent>();
        if (a.ClinchWith != Entity.Null || !e.Has<ClinchComponent>()) return;
        a.ClinchWith = o;
        var c = e.Get<ClinchComponent>();
        ref var move = ref e.Get<CombatMovementComponent>();
        move.ClinchYaw = c.BladeDegrees * MathF.PI / 180f + MathF.Atan2(2f * c.LateralOffset, MathF.Max(0.2f, CloseQuarters.Distance(e, o)));
        move.BumperScale = c.BumperScale;
    }

    // ------------------------------------------------------------------ what the clinch asks of the rest

    [Event]
    public void OnLimbCheck(Entity<GrabReachComponent> fighter, ref LimbCheckEvent ev)
    {
        if (!ev.Cancelled && SkeletonHierarchy.IsAlive(fighter.Comp.Hand)) ev.Cancelled = CombatRules.ArmLimb(ev.Limb, fighter.Comp.Hand.Get<HandComponent>().Left);
    }

    /// <summary>Held, or with a hand on someone, is no valid guard.</summary>
    [Event]
    public void OnGuardCheck(Entity<CombatActionComponent> fighter, ref GuardCheckEvent ev)
    {
        if (fighter.Comp.ClinchWith != Entity.Null) ev.Cancelled = true;
    }
}
