using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Every bleeding character tends its worst wound by itself once it is out of combat: the hand goes onto it and presses
/// (<see cref="CirculationSystem.PressWound"/>; NerveSystem poses the clutch). No key or brain asks for it. A character
/// counts as in combat while it swings, guards, staggers or is locked in a clash, for <see cref="CombatCooldown"/>
/// seconds after it last hit or was hit, and while a standing enemy (another team) is within <see cref="ThreatRadius"/>.
/// It also needs to be conscious enough to do it. The player's hold-to-press key still presses at any time.
/// Runs at Main / -60: after input, the brains and the combat layer, before the nerves (-53) and the circulation (-52).
/// </summary>
public sealed class WoundCareSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    /// <summary>Off: nobody presses a wound unless asked (tests, tools).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Seconds after the last blow given or taken before a character stops fighting and tends its wound.</summary>
    public float CombatCooldown { get; set; } = 3f;
    /// <summary>A standing enemy this close (m) keeps a character fighting instead of holding its wound.</summary>
    public float ThreatRadius { get; set; } = 5f;
    /// <summary>Wounds bleeding less than this (litres/s) are left alone; an artery is always held.</summary>
    public float TendBleedRate { get; set; } = 0.004f;
    /// <summary>Below this consciousness a character is too far gone to hold its wound.</summary>
    public float MinConsciousness { get; set; } = 0.3f;

    private readonly QueryDescription _bleeders = new QueryDescription().WithAll<CirculationComponent, TransformComponent>();
    private readonly QueryDescription _fighters = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private readonly Dictionary<Entity, float> _lastFight = new();
    private readonly List<(Entity E, Silk.NET.Maths.Vector3D<double> Pos, int Team)> _standing = new();
    private readonly List<Entity> _scratch = new();
    private float _time;
    private float _careAccum;

    /// <summary>Who tended a wound in the last update (tests, debug).</summary>
    public readonly HashSet<Entity> Tending = new();

    public override void Update(float deltaTime)
    {
        _time += MathF.Max(0f, deltaTime);
        _careAccum += MathF.Max(0f, deltaTime);
        if (_scratch.Count > 40 && _careAccum < 0.1f) return;
        _careAccum = 0f;
        Tending.Clear();
        if (!Enabled) return;

        _standing.Clear();
        Core.World.Query(in _fighters, (Entity e, ref TransformComponent t) =>
        {
            if (!Down(e)) _standing.Add((e, t.Position, TeamOf(e)));
        });

        _scratch.Clear();
        Core.World.Query(in _bleeders, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!SkeletonHierarchy.IsAlive(e) || e.Has<DeadComponent>()) continue;
            var worst = CirculationSystem.WorstPressable(e, e.Get<CirculationComponent>()); // no hand for it: nothing to do
            if (worst == null || (worst.Rate < TendBleedRate && !worst.Arterial)) continue;
            if (e.Has<NerveComponent>() && e.Get<NerveComponent>().Consciousness < MinConsciousness) continue;
            if (!CirculationSystem.CanPressWound(e)) continue; // out cold, dazed or in too much pain
            if (InCombat(e)) continue;
            CirculationSystem.PressWound(e);
            Tending.Add(e);
        }

        if (_lastFight.Count > 256)
            foreach (var dead in _lastFight.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _lastFight.Remove(dead);
    }

    /// <summary>Fighting now: busy in the combat layer, hit or hitting lately, or an enemy on its feet close by.</summary>
    public bool InCombat(Entity e)
    {
        if (e.Has<CombatActionComponent>())
        {
            ref var a = ref e.Get<CombatActionComponent>();
            if (a.State is not (CombatActionState.Idle or CombatActionState.Reloading or CombatActionState.Drawing or CombatActionState.Swapping)
                || a.Blocking || a.Intent.Attack || a.Intent.Block)
                _lastFight[e] = _time;
        }
        if (_lastFight.TryGetValue(e, out float t) && _time - t < CombatCooldown) return true;

        if (!e.Has<TransformComponent>()) return false;
        var me = e.Get<TransformComponent>().Position;
        int team = TeamOf(e);
        double r2 = ThreatRadius * (double)ThreatRadius;
        foreach (var (other, pos, otherTeam) in _standing)
            if (other != e && otherTeam != team && (pos - me).LengthSquared <= r2) return true;
        return false;
    }

    [Event]
    public void OnDamageDealt(ref DamageDealtEvent ev)
    {
        if (SkeletonHierarchy.IsAlive(ev.Target)) _lastFight[ev.Target] = _time;
        if (SkeletonHierarchy.IsAlive(ev.Attacker)) _lastFight[ev.Attacker] = _time;
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        // Blocked blows and shoves count too (no DamageDealtEvent for those).
        if (SkeletonHierarchy.IsAlive(ev.Target)) _lastFight[ev.Target] = _time;
    }

    private static int TeamOf(Entity e) => e.Has<AiComponent>() ? e.Get<AiComponent>().Team : 0;

    private static bool Down(Entity e) =>
        e.Has<DeadComponent>()
        || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().Dead || e.Get<HitReactionComponent>().Dying || e.Get<HitReactionComponent>().KnockedDown));
}
