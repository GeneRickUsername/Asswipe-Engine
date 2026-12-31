using System.Globalization;
using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Reads what a body is going through right now out of the systems that simulate it, as short lines with a rate or the
/// time left: death and dying (BodySystem, HitReactionSystem), unconsciousness and knockouts (NerveSystem,
/// KnockoutSystem), being stunned, staggered, knocked down or tumbling (KnockoutSystem, HitReactionSystem, RagdollSystem),
/// concussion (KnockoutComponent and NerveComponent daze), pain (NerveComponent), blood loss and oxygen
/// (CirculationComponent), hurt limbs (LimbConditionComponent) and the vital organs' integrity (OrganComponent).
/// Nothing here changes the body; ConditionTagSystem shows the lines over the character's head.
/// </summary>
public static class ConditionReadout
{
    /// <summary>Lines are only written while their value is at least this (pain points, concussion share, L/s).</summary>
    public const float MinPain = 1f;
    public const float MinDaze = 0.03f;
    public const float MinBleed = 0.0005f;
    /// <summary>NerveSystem's own concussion decay (per second); it is not on the component.</summary>
    public const float NerveDazeDecay = 0.08f;
    /// <summary>Root speed (m/s) above which a knocked-down body is still flying or tumbling rather than lying there.</summary>
    public const float TumbleSpeed = 2.2f;
    /// <summary>A limb is listed once it works at most this well.</summary>
    public const float LimbShown = 0.9f;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// Fills <paramref name="lines"/> with the character's conditions, most urgent first, then the vital organs.
    /// The systems are optional (null skips what needs them).
    /// </summary>
    public static void Describe(Entity rig, BodySystem? body, NerveSystem? nerves, RagdollSystem? ragdolls, List<ConditionLine> lines)
    {
        lines.Clear();
        if (!rig.IsAlive()) return;

        bool dead = rig.Has<DeadComponent>();
        bool hasReaction = rig.Has<HitReactionComponent>();
        var reaction = hasReaction ? rig.Get<HitReactionComponent>() : default;

        if (dead)
        {
            string cause = rig.Get<DeadComponent>().Cause;
            lines.Add(new("dead", string.IsNullOrEmpty(cause) ? "DEAD" : $"DEAD: {cause}", ConditionSeverity.Critical));
            AddOrgans(rig, body, lines);
            return;
        }

        if (hasReaction && reaction.Dying)
            lines.Add(new("dying", $"Dying · {Secs(reaction.DyingLeft)}", ConditionSeverity.Critical));

        AddConsciousness(rig, nerves, lines);
        AddStun(rig, hasReaction, reaction, nerves, ragdolls, lines);
        AddFight(rig, lines);
        AddConcussion(rig, lines);
        AddPain(rig, lines);
        AddCirculation(rig, body, lines);
        if (rig.Has<PressureLimitsComponent>() && rig.Get<PressureLimitsComponent>().Hurting > 0f)
            lines.Add(new("pressure", "Harmful pressure", ConditionSeverity.Serious));
        AddLimbs(rig, lines);
        AddWounds(rig, lines);
        AddOrgans(rig, body, lines);
    }

    // -----------------------------------------------------------------------------------------------------------------

    private static void AddConsciousness(Entity rig, NerveSystem? nerves, List<ConditionLine> lines)
    {
        if (!rig.Has<NerveComponent>()) return;
        var n = rig.Get<NerveComponent>();
        // A knockout writes its own line (with the time it stays out).
        bool knockedOut = rig.Has<KnockoutComponent>() && rig.Get<KnockoutComponent>().State is KnockoutState.Falling or KnockoutState.Out;
        if (knockedOut) return;
        if (n.Unconscious)
            lines.Add(new("conscious", $"Unconscious · wakes in {Secs(n.UnconsciousLeft)}", ConditionSeverity.Critical));
        // On its feet but not all there (KnockoutSystem's dazed wander): it can't fight or steer.
        bool down = rig.Has<HitReactionComponent>() && rig.Get<HitReactionComponent>().KnockedDown;
        if (n.Dazed >= 0.5f && !down && !(rig.Has<KnockoutComponent>() && rig.Get<KnockoutComponent>().State != KnockoutState.None))
            lines.Add(new("dazed", n.Groggy > 0f ? $"Coming round · {Secs(n.Groggy)}" : "Dazed · wandering", ConditionSeverity.Serious));
    }

    /// <summary>Where it stands in a fight: held, bound or out of guard, any of them at once.</summary>
    private static void AddFight(Entity rig, List<ConditionLine> lines)
    {
        if (ClinchSystem.InClinch(rig)) lines.Add(new("clinch", "Grappling", ConditionSeverity.Info));
        if (BindSystem.IsBound(rig))
        {
            float control = rig.Get<BindComponent>().Control;
            string who = control > 0.1f ? " · in control" : control < -0.1f ? " · losing it" : "";
            lines.Add(new("bind", (rig.Get<BindComponent>().Armed ? "Weapon bound" : "Arm bound") + who, ConditionSeverity.Info));
        }
        if (GuardRecoverySystem.IsOut(rig)) lines.Add(new("guard", "Out of guard", ConditionSeverity.Mild));
    }

    /// <summary>Consciousness under which the tag reads Fading (it gets up dazed between the faint line and this).</summary>
    public const float FadingLine = 0.75f;

    private static void AddStun(Entity rig, bool hasReaction, in HitReactionComponent reaction, NerveSystem? nerves, RagdollSystem? ragdolls, List<ConditionLine> lines)
    {
        if (rig.Has<KnockoutComponent>())
        {
            var ko = rig.Get<KnockoutComponent>();
            switch (ko.State)
            {
                case KnockoutState.Woozy:
                    lines.Add(new("stun", $"Stunned · {Secs(ko.Duration - ko.Time)}", ConditionSeverity.Serious));
                    break;
                case KnockoutState.Falling:
                    lines.Add(new("stun", $"Knocked out · {Secs(ko.CollapseTime - ko.Time + ko.OutTime)}", ConditionSeverity.Critical));
                    return;
                case KnockoutState.Out:
                    lines.Add(new("stun", $"Knocked out · {Secs(ko.OutTime - ko.Time)}", ConditionSeverity.Critical));
                    return;
            }
        }

        if (!hasReaction || reaction.Dead || reaction.Dying) return;

        if (!reaction.KnockedDown) return;
        if (reaction.Stumbling)
        {
            lines.Add(new("down", "Stumbling", ConditionSeverity.Mild));
            return;
        }
        if (reaction.SelfRagdoll)
        {
            lines.Add(new("down", "Limp (on purpose)", ConditionSeverity.Info));
            return;
        }

        float speed = ragdolls?.RootBodySpeed(rig) ?? 0f;
        if (speed >= TumbleSpeed)
        {
            lines.Add(new("down", $"Thrown · {speed.ToString("0.0", Inv)} m/s", ConditionSeverity.Serious));
            return;
        }
        if (reaction.HeldDown)
        {
            string why = HeldDownReason(rig, nerves);
            lines.Add(new("down", why.Length > 0 ? $"Down · {why}" : "Down", ConditionSeverity.Serious));
            return;
        }
        if (reaction.Struggling)
        {
            lines.Add(new("down", "Struggling to rise", ConditionSeverity.Serious));
            return;
        }
        if (reaction.RightingTime > 0f)
        {
            lines.Add(new("down", "Getting up", ConditionSeverity.Mild));
            return;
        }
        if (GetUpSystem.StandingStrength(rig) < GetUpSystem.Config(rig).GetUpMinStrength)
        {
            lines.Add(new("down", "Down · the legs won't hold it", ConditionSeverity.Serious));
            return;
        }
        float left = MathF.Max(0f, reaction.GetUpDelay - reaction.StillTime);
        lines.Add(new("down", $"Knocked down · up in {Secs(left)}", ConditionSeverity.Mild));
    }

    private static string HeldDownReason(Entity rig, NerveSystem? nerves)
    {
        if (!rig.Has<NerveComponent>()) return string.Empty;
        var n = rig.Get<NerveComponent>();
        if (n.ForcedDown > 0f) return $"ragdoll {Secs(n.ForcedDown)}";
        if (n.Unconscious) return $"out cold {Secs(n.UnconsciousLeft)}";
        if (n.InPain) return $"in too much pain to rise {Secs(n.PainLeft)}";
        return string.Empty;
    }

    private static void AddConcussion(Entity rig, List<ConditionLine> lines)
    {
        // Head blows build daze (KnockoutComponent): at 100% the character is rocked.
        if (rig.Has<KnockoutComponent>())
        {
            var ko = rig.Get<KnockoutComponent>();
            if (ko.Daze >= MinDaze * ko.WoozyAt)
            {
                float share = ko.Daze / MathF.Max(0.01f, ko.WoozyAt);
                // It only wears off on the feet (not while out cold or falling).
                string clears = ko.State is KnockoutState.None or KnockoutState.Woozy && ko.DazeDecay > 0f
                    ? $" · clears in {Secs(ko.Daze / ko.DazeDecay)}" : string.Empty;
                var sev = share >= 1f ? ConditionSeverity.Serious : share >= 0.5f ? ConditionSeverity.Mild : ConditionSeverity.Info;
                lines.Add(new("daze", $"Dazed {Pct(share)}{clears}", sev));
            }
        }

        // Brain damage concussion (NerveComponent): darkens consciousness while it lasts.
        if (rig.Has<NerveComponent>())
        {
            float daze = rig.Get<NerveComponent>().Daze;
            if (daze >= MinDaze)
            {
                var sev = daze >= 0.6f ? ConditionSeverity.Critical : daze >= 0.25f ? ConditionSeverity.Serious : ConditionSeverity.Mild;
                lines.Add(new("concussion", $"Concussion {Pct(daze)} · clears in {Secs(daze / NerveDazeDecay)}", sev));
            }
        }
    }

    private static void AddPain(Entity rig, List<ConditionLine> lines)
    {
        if (!rig.Has<NerveComponent>()) return;
        var n = rig.Get<NerveComponent>();
        if (!n.InPain) return;
        lines.Add(new("pain", $"In pain · {Secs(n.PainLeft)}", ConditionSeverity.Serious));
    }

    private static void AddCirculation(Entity rig, BodySystem? body, List<ConditionLine> lines)
    {
        if (!rig.Has<CirculationComponent>()) return;
        var c = rig.Get<CirculationComponent>();
        if (!c.Initialized) return;

        float heart = body?.Function(rig, OrganKind.Heart) ?? 1f;
        if (heart <= 0.05f)
            lines.Add(new("heart", "Heart stopped", ConditionSeverity.Critical));
        else if (c.Oxygen < 0.6f)
            lines.Add(new("oxygen", $"Low oxygen {Pct(c.Oxygen)}", c.Oxygen < 0.3f ? ConditionSeverity.Critical : ConditionSeverity.Serious));

        if (rig.Has<BreathingComponent>() && rig.Get<BreathingComponent>() is { Holding: true } held)
            lines.Add(new("air", $"Holding breath · {Secs(held.HeldSeconds)}", held.HeldSeconds < 15f ? ConditionSeverity.Critical : ConditionSeverity.Serious));
        else if (rig.Has<BreathingComponent>() && rig.Get<BreathingComponent>().AirShare is < 0.9f and var share)
            lines.Add(share <= 0f ? new("air", "No air to breathe", ConditionSeverity.Critical)
                : new("air", $"Thin air: a breath gives {Pct(share)}", share < 0.4f ? ConditionSeverity.Serious : ConditionSeverity.Mild));

        float fraction = c.BloodFraction;
        if (c.Bleeding >= MinBleed)
        {
            bool arterial = false;
            if (c.Bleeds != null) foreach (var b in c.Bleeds) arterial |= b.Arterial;
            float external = MathF.Max(0f, c.Bleeding - c.InternalBleeding);
            var sb = new StringBuilder(arterial ? "Arterial bleed " : "Bleeding ");
            sb.Append((c.Bleeding * 1000f).ToString("0", Inv)).Append(" mL/s");
            if (c.InternalBleeding >= MinBleed && external < MinBleed) sb.Append(" (internal)");
            else if (c.InternalBleeding >= MinBleed) sb.Append(" (").Append((c.InternalBleeding * 1000f).ToString("0", Inv)).Append(" internal)");
            // At this rate (clotting slows it, so it is the soonest it could happen).
            float faintAt = c.FaintBlood * c.MaxBlood, deathAt = c.NoPerfusionBlood * c.MaxBlood;
            if (c.Blood > faintAt) sb.Append(" · faint in ").Append(Secs((c.Blood - faintAt) / c.Bleeding));
            else sb.Append(" · no blood to the organs in ").Append(Secs((c.Blood - deathAt) / c.Bleeding));
            if (c.Press > 0.1f) sb.Append(" · pressed");
            var sev = arterial || c.Bleeding >= 0.05f ? ConditionSeverity.Critical : c.Bleeding >= 0.01f ? ConditionSeverity.Serious : ConditionSeverity.Mild;
            lines.Add(new("bleed", sb.ToString(), sev));
        }

        if (fraction < 0.98f)
        {
            var sev = fraction <= c.FaintBlood ? ConditionSeverity.Critical : fraction <= (c.FaintBlood + 1f) * 0.5f ? ConditionSeverity.Serious : ConditionSeverity.Mild;
            lines.Add(new("blood", $"Blood {c.Blood.ToString("0.00", Inv)}/{c.MaxBlood.ToString("0.0", Inv)} L ({Pct(fraction)})", sev));
        }
    }

    private static void AddLimbs(Entity rig, List<ConditionLine> lines)
    {
        if (!rig.Has<LimbConditionComponent>()) return;
        var c = rig.Get<LimbConditionComponent>();
        var sb = new StringBuilder();
        float worst = 1f;
        foreach (var (limb, name) in Limbs)
        {
            float f = c.Function(limb);
            if (f > LimbShown) continue;
            worst = MathF.Min(worst, f);
            if (sb.Length > 0) sb.Append("  ");
            sb.Append(name).Append(' ').Append(Pct(f));
        }
        if (sb.Length == 0) return;
        var sev = worst <= 0.35f ? ConditionSeverity.Serious : ConditionSeverity.Mild;
        lines.Add(new("limbs", "Hurt " + sb, sev));
    }

    /// <summary>The worst few wounds, in words.</summary>
    private static void AddWounds(Entity rig, List<ConditionLine> lines)
    {
        if (WoundWork.Of(rig) is not { } wounds) return;
        int line = 0;
        foreach (var w in wounds.All.Where(w => w.Damage >= WoundShown).OrderByDescending(w => w.Damage).Take(WoundLines))
            lines.Add(new($"wound{line++}", WoundWords.Of(w, wounds.Rules), w.State == WoundState.Open || !w.Heals ? ConditionSeverity.Serious : ConditionSeverity.Mild));
    }

    /// <summary>Wounds listed at most, and the least damage of one that is worth a line.</summary>
    private const int WoundLines = 3;
    private const float WoundShown = 5f;

    private static readonly (Limb, string)[] Limbs = { (Limb.ArmL, "L arm"), (Limb.ArmR, "R arm"), (Limb.LegL, "L leg"), (Limb.LegR, "R leg") };

    /// <summary>Every vital organ's integrity (health / max), in body-plan order, three on a line.</summary>
    private static void AddOrgans(Entity rig, BodySystem? body, List<ConditionLine> lines)
    {
        if (body == null) return;
        var organs = body.Organs(rig);
        if (organs.Count == 0) return;

        var sb = new StringBuilder();
        float worst = 1f;
        int onLine = 0, line = 0;
        foreach (var o in organs)
        {
            if (!o.IsAlive() || !o.Has<OrganComponent>()) continue;
            var organ = o.Get<OrganComponent>();
            float f = organ.Function;
            // Whole eyes and ears go without saying.
            if (organ.Kind is OrganKind.Eye or OrganKind.Ear && f >= SenseShown) continue;
            worst = MathF.Min(worst, f);
            if (onLine > 0) sb.Append("  ");
            sb.Append(OrganName(organ)).Append(' ').Append(Pct(f));
            if (++onLine == 3)
            {
                lines.Add(new($"organs{line++}", sb.ToString(), OrganSeverity(worst)));
                sb.Clear(); onLine = 0; worst = 1f;
            }
        }
        if (onLine > 0) lines.Add(new($"organs{line}", sb.ToString(), OrganSeverity(worst)));
    }

    /// <summary>Eyes and ears are listed when they work less well than this.</summary>
    private const float SenseShown = 0.95f;

    private static ConditionSeverity OrganSeverity(float worst) =>
        worst <= 0f ? ConditionSeverity.Critical : worst < 0.5f ? ConditionSeverity.Serious : worst < 0.95f ? ConditionSeverity.Mild : ConditionSeverity.Info;

    /// <summary>"LungL" â†’ "Lung L"; a bare kind name otherwise.</summary>
    private static string OrganName(in OrganComponent organ)
    {
        string id = string.IsNullOrEmpty(organ.Id) ? organ.Kind.ToString() : organ.Id;
        if (id.Length > 1 && (id.EndsWith('L') || id.EndsWith('R')) && char.IsLower(id[^2])) return id[..^1] + " " + id[^1];
        return id;
    }

    // -----------------------------------------------------------------------------------------------------------------

    /// <summary>"0.8s", "12s", "2m 05s", "âˆž".</summary>
    public static string Secs(float s)
    {
        if (!float.IsFinite(s) || s > 5999f) return "âˆž";
        s = MathF.Max(0f, s);
        if (s < 10f) return s.ToString("0.0", Inv) + "s";
        if (s < 60f) return s.ToString("0", Inv) + "s";
        int whole = (int)MathF.Round(s);
        return $"{whole / 60}m {(whole % 60).ToString("00", Inv)}s";
    }

    public static string Pct(float share) => (Math.Clamp(share, 0f, 9.99f) * 100f).ToString("0", Inv) + "%";

    /// <summary>sRGB text colour for a severity.</summary>
    public static Vector4 Color(ConditionSeverity severity) => severity switch
    {
        ConditionSeverity.Critical => new Vector4(1f, 0.32f, 0.28f, 1f),
        ConditionSeverity.Serious => new Vector4(1f, 0.62f, 0.25f, 1f),
        ConditionSeverity.Mild => new Vector4(1f, 0.9f, 0.45f, 1f),
        _ => new Vector4(0.78f, 0.8f, 0.84f, 1f),
    };
}

