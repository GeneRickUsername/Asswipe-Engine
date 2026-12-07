using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public enum WeaponKind : byte
{
    Unarmed = 0,
    Blade,
    Blunt,
    Shield,
    Firearm,
    Bow,
    Throwable
}

/// <summary>
/// A weapon as the combat layer sees it (<c>- type: combatWeapon</c>): how it swings, what it throws, how it guards, and
/// for guns and bows which <see cref="AmmoPrototype"/> it fires. Every hit it makes goes through the shared
/// <see cref="DamageModel"/>, and its guard (or shield) is resolved through the same model when it is hit.
/// </summary>
public sealed class CombatWeaponPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public WeaponKind Kind = WeaponKind.Blade;

    /// <summary>Damage type of its melee hits (Blade, Blunt or Unarmed).</summary>
    public DamageType DamageType = DamageType.Blade;
    /// <summary>Effective striking mass (weapon plus arm) in kg.</summary>
    public float MassKg = 1.5f;
    /// <summary>Speed of the striking part at the moment of contact (m/s).</summary>
    public float SwingSpeed = 12f;
    public float BaseDamage = 30f;
    public float Sharpness = 0f;
    /// <summary>Reach from the chest (m).</summary>
    public float Reach = 1.3f;
    /// <summary>Needs both hands (bows, rifles, big hammers): the offhand shield is slung and does not guard.</summary>
    public bool TwoHanded;
    /// <summary>Seconds to put away the previous weapon and draw this one.</summary>
    public float DrawTime = 0.35f;

    /// <summary>The light-attack combo, in order. Pressing attack during a chain window plays the next one.</summary>
    public List<AttackDefinition> Combo = new();
    /// <summary>Optional heavy attack (slower, more momentum, can break guards).</summary>
    public AttackDefinition? Heavy;

    /// <summary>Can be thrown (knives, axes, rocks, and any blade as a desperation throw). Throwing empties the slot.</summary>
    public bool Throwable;
    /// <summary>Release speed when thrown (m/s).</summary>
    public float ThrowSpeed = 16f;
    /// <summary>Copies carried for stackable throwables (throwing knives); 0 = the weapon itself.</summary>
    public int Count = 0;

    /// <summary>Guns and bows: round fired.</summary>
    public ProtoId<AmmoPrototype> Ammo = default;
    /// <summary>Optional firearm data (magazine, fire modes) shared with the weapon editor.</summary>
    public ProtoId<RangedWeaponPrototype> Ranged = default;
    public int MagazineSize = 0;
    public float FireInterval = 0.25f;
    public float ReloadTime = 1.4f;
    /// <summary>Bows: seconds of draw for full arrow speed (released early = slower arrow).</summary>
    public float DrawSeconds = 0.6f;

    /// <summary>Guard arc (degrees, total) in front of the character this weapon (or shield) can block.</summary>
    public float GuardArcDegrees = 100f;
    /// <summary>Share of a blocked melee hit's damage the guard absorbs (0..1).</summary>
    public float GuardAbsorb = 0.6f;
    /// <summary>Largest impulse (N*s) the guard holds; above it the guard breaks and the defender staggers.</summary>
    public float GuardStrength = 30f;
    /// <summary>Seconds after raising the guard in which a hit is parried (deflected back into the attacker).</summary>
    public float ParryWindow = 0.15f;
    /// <summary>Shield layers, outermost first: blocked bullets, arrows and blades are resolved against these first.</summary>
    public List<ArmorLayerDefinition> ShieldLayers = new();

    public bool IsRanged => Kind is WeaponKind.Firearm or WeaponKind.Bow;
}

public enum AttackHeight : byte
{
    Mid = 0,
    High,
    Low
}

public sealed class AttackDefinition
{
    public string Name = "Attack";
    public float Windup = 0.12f;
    public float Active = 0.1f;
    public float Recovery = 0.25f;
    /// <summary>Multiplies the weapon's swing speed (momentum and energy).</summary>
    public float SpeedScale = 1f;
    public float DamageScale = 1f;
    public AttackHeight Height = AttackHeight.Mid;
    /// <summary>Lunge distance during the active window (m).</summary>
    public float Lunge = 0.2f;

    /// <summary>
    /// The limb that lands the blow. During the active window the hit sweep follows this limb (from its shoulder or hip
    /// out to its hand or foot, plus the weapon's length past the hand) instead of a straight cast in front of the chest.
    /// </summary>
    public AttackLimb Limb = AttackLimb.HandR;

    /// <summary>Arm, spine and head override (bones above the hips). Leave out to keep the locomotion's upper body.</summary>
    public AttackPoseOverride? Upper;
    /// <summary>Leg override (thighs, shins, feet). Leave out to keep the locomotion's legs, so the attack can be thrown on the move.</summary>
    public AttackPoseOverride? Lower;

    /// <summary>
    /// A pose chain: the attack plays these poses in order, each blending in from the one before over its own
    /// <see cref="AttackPoseStep.Duration"/> (for example 1.0 s from pose 1 to pose 2, then 0.2 s from pose 2 to pose 3).
    /// Steps marked <see cref="AttackPoseStep.Strike"/> form the active (hit) window: the steps before them are the
    /// windup, the steps after them plus <see cref="Return"/> are the recovery. When set, the chain replaces
    /// <see cref="Windup"/>/<see cref="Active"/>/<see cref="Recovery"/> and the <see cref="Upper"/>/<see cref="Lower"/> overrides.
    /// </summary>
    public List<AttackPoseStep> Steps = new();
    /// <summary>Seconds to blend from the chain's last pose back to locomotion.</summary>
    public float Return = 0.25f;
    /// <summary>Plays the whole chain faster (above 1) or slower (below 1).</summary>
    public float TimeScale = 1f;

    public bool HasChain => Steps is { Count: > 0 };
}

/// <summary>Which body half a pose step drives.</summary>
public enum AttackBody : byte
{
    Full = 0,
    Upper,
    Lower,
}

/// <summary>How a pose step's blend accelerates.</summary>
public enum StepEase : byte
{
    Smooth = 0,
    Linear,
    /// <summary>Starts slow, ends fast (a strike that whips through).</summary>
    In,
    /// <summary>Starts fast, ends slow (settling into a guard).</summary>
    Out,
    /// <summary>Snaps to the pose at the step's start.</summary>
    Step,
}

/// <summary>One link of an attack's pose chain.</summary>
public sealed class AttackPoseStep
{
    public ProtoId<PosePrototype> Pose = default;
    /// <summary>Optional leg pose for this step. When set, <see cref="Pose"/> drives the upper body and this drives the legs.</summary>
    public ProtoId<PosePrototype> Legs = default;
    /// <summary>Seconds to blend from the previous pose (or locomotion, for the first step) into this one.</summary>
    public float Duration = 0.2f;
    /// <summary>Seconds to hold this pose after reaching it.</summary>
    public float Hold = 0f;
    public StepEase Ease = StepEase.Smooth;
    public AttackBody Body = AttackBody.Full;
    /// <summary>This step is part of the active window: the limb sweep checks for hits while it plays.</summary>
    public bool Strike = false;
    /// <summary>Blend weight of this pose over locomotion (a light jab can drive the arms only partly).</summary>
    public float Weight = 1f;

    public float Length => MathF.Max(0f, Duration) + MathF.Max(0f, Hold);
}

/// <summary>Timing and sampling of <see cref="AttackDefinition.Steps"/> pose chains.</summary>
public static class AttackChain
{
    /// <summary>Windup, active and recovery seconds of an attack: from its chain when it has one, else its own fields.</summary>
    public static (float Windup, float Active, float Recovery) Timing(AttackDefinition atk)
    {
        if (!atk.HasChain) return (atk.Windup, atk.Active, atk.Recovery);
        StrikeRange(atk, out int first, out int last);
        float scale = 1f / MathF.Max(0.05f, atk.TimeScale);
        float windup = 0f, active = 0f, recovery = MathF.Max(0f, atk.Return);
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            float len = atk.Steps[i].Length;
            if (i < first) windup += len;
            else if (i <= last) active += len;
            else recovery += len;
        }
        return (MathF.Max(1e-3f, windup * scale), MathF.Max(1e-3f, active * scale), MathF.Max(1e-3f, recovery * scale));
    }

    /// <summary>First and last strike steps (the last step when none is marked).</summary>
    public static void StrikeRange(AttackDefinition atk, out int first, out int last)
    {
        first = last = -1;
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            if (!atk.Steps[i].Strike) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) first = last = atk.Steps.Count - 1;
    }

    /// <summary>Seconds into the chain (unscaled, as authored) for an attack in <paramref name="state"/> at <paramref name="stateTime"/>.</summary>
    public static float ChainTime(AttackDefinition atk, CombatActionState state, float stateTime)
    {
        var (w, a, _) = Timing(atk);
        float t = state switch
        {
            CombatActionState.Windup => stateTime,
            CombatActionState.Active => w + stateTime,
            CombatActionState.Recovery => w + a + stateTime,
            _ => 0f,
        };
        return t * MathF.Max(0.05f, atk.TimeScale);
    }

    /// <summary>
    /// Where the chain is at <paramref name="time"/> (authored seconds): blending from step <paramref name="from"/> (-1 =
    /// locomotion) into step <paramref name="to"/> (-1 = back to locomotion, after the last step) at eased weight
    /// <paramref name="weight"/>.
    /// </summary>
    public static void Sample(AttackDefinition atk, float time, out int from, out int to, out float weight)
    {
        float t = MathF.Max(0f, time);
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            var step = atk.Steps[i];
            float d = MathF.Max(0f, step.Duration);
            if (t < d)
            {
                from = i - 1; to = i;
                weight = Ease(step.Ease, d > 1e-5f ? t / d : 1f);
                return;
            }
            t -= d;
            if (t < MathF.Max(0f, step.Hold)) { from = i - 1; to = i; weight = 1f; return; }
            t -= MathF.Max(0f, step.Hold);
        }
        from = atk.Steps.Count - 1; to = -1;
        float r = MathF.Max(0f, atk.Return);
        weight = r > 1e-5f ? Ease(StepEase.Smooth, Math.Clamp(t / r, 0f, 1f)) : 1f;
    }

    public static float Ease(StepEase ease, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return ease switch
        {
            StepEase.Linear => t,
            StepEase.In => t * t * t,
            StepEase.Out => 1f - (1f - t) * (1f - t) * (1f - t),
            StepEase.Step => 1f,
            _ => t * t * (3f - 2f * t),
        };
    }
}

/// <summary>The limb an attack strikes with.</summary>
public enum AttackLimb : byte
{
    HandR = 0,
    HandL,
    FootR,
    FootL,
}

/// <summary>
/// One body half of an attack's animation: a windup pose blended in over the windup, a strike pose snapped to over the
/// active window (overshooting by <see cref="Overshoot"/> for follow-through), and both eased out over the recovery.
/// Poses are <see cref="PosePrototype"/> assets (Assets/Prototypes/Poses), so they can be re-authored in the Animation Editor.
/// </summary>
public sealed class AttackPoseOverride
{
    public ProtoId<PosePrototype> Windup = default;
    public ProtoId<PosePrototype> Strike = default;
    /// <summary>Follow-through past the strike pose at the end of the active window (0 = none, 0.2 = 20%).</summary>
    public float Overshoot = 0.15f;
    /// <summary>Overall weight of this half's override (lets a light jab only partly override the walk's arms).</summary>
    public float Weight = 1f;
}
