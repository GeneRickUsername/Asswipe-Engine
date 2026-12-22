using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// How a fighter reacts to a blow meeting a guard or bouncing off hard armor: a parried or guard-broken fighter staggers
/// (actions stop for its stagger time and the weapon arm recoils), and a blocked blow tells the riposte system who was
/// stopped. Tuned by the fighter's <see cref="StaggerConfigComponent"/>.
/// </summary>
public sealed class CombatReactionSystem : EntitySystem
{
    [Dependency] private RiposteSystem _riposte = default!;
    [Dependency] private HitReactionSystem _reactions = default!;
    [Dependency] private ParrySystem _parry = default!;

    public static StaggerConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StaggerConfigComponent>() ? e.Get<StaggerConfigComponent>() : new StaggerConfigComponent();

    [Event]
    public void OnHitDefended(ref HitDefendedEvent ev)
    {
        // Melee parries are settled in ParrySystem.TryParry (the weapon is knocked off its line; nobody is staggered).
        if (_parry.SuppressHitDefendedReaction) return;
        switch (ev.Outcome)
        {
            case DefenseOutcome.Parried:
                Stagger(ev.Attacker, Config(ev.Attacker).ParryScale, ev.Force);
                _riposte.BlockedBy(ev.Attacker, ev.Target, ev.Bone, 0f);
                break;
            case DefenseOutcome.GuardBroken:
                Stagger(ev.Target, Config(ev.Target).GuardBreakScale, 0f);
                break;
            case DefenseOutcome.Blocked:
                // A weapon or shield took it on the guard: the attacker can't strike again straight away, and the
                // defender can answer with the free hand.
                _riposte.BlockedBy(ev.Attacker, ev.Target, ev.Bone, 0f);
                break;
            case DefenseOutcome.None when ev.Force > 0f:
                Stagger(ev.Attacker, Config(ev.Attacker).ArmorRecoilScale, ev.Force); // blade bounced off hard armor
                break;
        }
    }

    /// <summary>Knocks a character off balance: actions stop for its stagger time and the weapon arm recoils.</summary>
    public void Stagger(Entity e, float scale, float recoilImpulse)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CombatActionComponent>()) return;
        var cfg = Config(e);
        ref var a = ref e.Get<CombatActionComponent>();
        a.Blocking = false;
        a.GuardRaise = 0f;
        a.ChainQueued = a.ThrowQueued = false;
        a.ComboIndex = 0;
        CombatRules.Enter(ref a, CombatActionState.Staggered, a.StaggerTime * scale);
        // Bare fists recoil in the animation (AttackAnimationSystem's crossfade out of the cut-off punch), not by throwing
        // the forearm into a partial ragdoll, which made the arms flail between keys.
        bool unarmed = e.Has<NaturalWeaponsComponent>() && new WeaponView(e).Current < 0;
        if (recoilImpulse > 0f && !unarmed && e.Has<TransformComponent>())
        {
            var t = e.Get<TransformComponent>();
            Vector3 back = -CombatRules.Facing(t);
            var point = t.Position + (CombatRules.Up(t) * cfg.RecoilHeight).ToDouble();
            _reactions.React(new CharacterHitEvent(e, cfg.RecoilBone, point, back, MathF.Max(recoilImpulse, cfg.MinRecoilImpulse), 0f, HitFlags.Blocked));
        }
    }
}
