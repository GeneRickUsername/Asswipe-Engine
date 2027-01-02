using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Procedural riposte counter system: when a fighter presses attack during a post-parry or post-bind
/// <see cref="CombatActionComponent.CounterWindow"/>, cancels the guard straight into a fast counter-technique
/// (accelerated windup, school-specific riposte strike) against <see cref="CombatActionComponent.CounterFrom"/>.
/// </summary>
public sealed class CounterSystem : EntitySystem
{
    public (Entity From, Entity At, AttackLimb Hand, string Move, string Spot) LastCounter { get; private set; }
    public int CounterCount { get; private set; }

    public bool TryCounter(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, in CombatActionIntent intent)
    {
        if (a.CounterWindow <= 0f || w == null || w.IsRanged || w.HasMoves) return false;
        if (!intent.Attack && !intent.Heavy) return false;
        if (a.State is not (CombatActionState.Idle or CombatActionState.Recovery)) return false;

        if (!e.Has<CombatStyleComponent>())
            AddComponent(e, new CombatStyleComponent());
        ref var style = ref e.Get<CombatStyleComponent>();

        bool armed = w.Kind != WeaponKind.Unarmed;
        var kind = SelectRiposteTechnique(style.SwordStyle, style.UnarmedStyle, armed, intent.Direction, intent.Heavy);
        var spec = CombatStyleCatalog.SpecOf(kind);
        if (spec.Kind == CombatTechniqueKind.None) return false;

        var cost = style.CurrentCost(armed);
        style.ActiveTechnique = spec.Kind;
        style.TechniquePhase = 0f;
        style.ActiveGuard = spec.FollowGuard;
        style.ActiveCost = cost;

        Entity target = a.CounterFrom;
        AttackLimb hand = a.CounterHand;
        string spot = a.CounterLimbBone ?? "chest";

        a.CounterWindow = 0f;
        a.Countering = true;
        a.HeavyAttack = intent.Heavy;
        a.Blocking = false;
        a.Defense = AutoDefense.None;
        a.DefendWeight = a.DefendVelocity = 0f;
        a.ChainQueued = a.ThrowQueued = a.Feinting = false;
        a.StrikeTarget = target;
        a.AimOverride = spot;

        // Riposte advantage: 32% faster windup off the opponent's deflected line.
        float windup = MathF.Max(0.08f, spec.WindupSec * cost.WindupMult * 0.68f);
        CombatRules.Enter(ref a, CombatActionState.Windup, windup);

        LastCounter = (e, target, hand, spec.Kind.ToString(), spot);
        CounterCount++;
        return true;
    }

    public static CombatTechniqueKind SelectRiposteTechnique(
        SwordSchool sword, UnarmedSchool unarmed, bool armed, MoveDirection dir, bool heavy)
    {
        if (armed)
        {
            return sword switch
            {
                SwordSchool.WesternLongsword => heavy ? CombatTechniqueKind.Zwerchhau
                    : dir == MoveDirection.Forward ? CombatTechniqueKind.Stich
                    : CombatTechniqueKind.Krumphau,
                SwordSchool.EasternKenjutsu => heavy ? CombatTechniqueKind.Kesagiri
                    : dir == MoveDirection.Forward ? CombatTechniqueKind.Tsuki
                    : CombatTechniqueKind.KoteUchi,
                _ => dir == MoveDirection.Forward ? CombatTechniqueKind.NamelessThrust : CombatTechniqueKind.NamelessChop,
            };
        }

        return unarmed switch
        {
            UnarmedSchool.BoxingMuayThai => heavy ? CombatTechniqueKind.Cross
                : dir == MoveDirection.Forward ? CombatTechniqueKind.ElbowSlash
                : CombatTechniqueKind.LeadHook,
            UnarmedSchool.JudoRingen => heavy ? CombatTechniqueKind.Uppercut : CombatTechniqueKind.Jab,
            _ => CombatTechniqueKind.Cross,
        };
    }
}
