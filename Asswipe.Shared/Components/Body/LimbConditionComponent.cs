using Arch.Core.Extensions;
using YamlDotNet.Serialization;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// How hurt each arm and leg is (<c>- type: LimbCondition</c>). It is the sum of the wounds on the limb
/// (upper arm, forearm, hand; thigh, shin, foot; <see cref="WoundsComponent"/>), and heals as they do. A limb's <see cref="Function"/> (1 whole ..
/// 0 useless) is what the rest of the body reads: a hurt leg limps, buckles and catches the body's balance less well; a hurt
/// arm strikes and guards weaker and its muscles in an active ragdoll are weaker; pain takes muscle from all of them
/// (<see cref="MotorGain"/>) until the character sags and goes down under its own weight.
/// </summary>
public struct LimbConditionComponent : IComponent
{
    /// <summary>Damage that leaves a limb useless (function 0). Function falls off as the square root of the share, so
    /// the first hits on a limb tell.</summary>
    public float MaxDamage = 60f;
    /// <summary>Damage healed per second on each limb, with its wounds closed.</summary>
    public float HealRate = 0.15f;
    /// <summary>The least a limb works however hurt it is (a broken leg still props a little).</summary>
    public float MinFunction = 0.1f;

    /// <summary>What each limb's wounds add up to. WoundWork changes the wounds and then these.</summary>
    [YamlIgnore] public float ArmL, ArmR, LegL, LegR;
    /// <summary>What the arms themselves can do, before their wounds: 1 for one's own, 0 for one that is gone. ArmSystem sets it.</summary>
    [YamlIgnore] public float WorksL = 1f, WorksR = 1f;
    /// <summary>Muscle gain from pain and shock (1 none .. 0 nothing left), set by LimbConditionSystem.</summary>
    [YamlIgnore] public float MotorGain = 1f;
    /// <summary>
    /// How much oxygen the blood can give the limbs now (<see cref="MinAvailability"/> .. 1): limbs draw their oxygen straight
    /// from the bloodstream, so thin blood means tired limbs. One more multiplier on movement and limb speed (NerveSystem),
    /// and on how hard the legs brace. LimbConditionSystem sets it.
    /// </summary>
    [YamlIgnore] public float Availability = 1f;
    /// <summary>The least they work however winded (so a body never locks up).</summary>
    public float MinAvailability = 0.15f;
    /// <summary>Oxygen (blood saturation) one attack takes from the blood, shared by the arms and legs doing it.</summary>
    public float AttackOxygen = 0.2f;
    /// <summary>Oxygen per second at full effort: running (legs), guarding (arms), walking (legs, per share of the run speed).</summary>
    public float SprintOxygen = 0.25f;
    public float GuardOxygen = 0.1f;
    public float WalkOxygen = 0.03f;
    /// <summary>Last frame's powered action, for edge detection (an attack is charged when it starts).</summary>
    [YamlIgnore] public byte PrevAction;
    /// <summary>Buckle pulse of each leg (0..1, decays): the knee giving way under weight.</summary>
    [YamlIgnore] public float BuckleL, BuckleR;
    [YamlIgnore] public float BuckleTimer;

    public LimbConditionComponent() { }

    public readonly float Damage(Limb limb) => limb switch { Limb.ArmL => ArmL, Limb.ArmR => ArmR, Limb.LegL => LegL, _ => LegR };

    public void Hurt(Limb limb, float damage)
    {
        switch (limb)
        {
            case Limb.ArmL: ArmL += damage; break;
            case Limb.ArmR: ArmR += damage; break;
            case Limb.LegL: LegL += damage; break;
            default: LegR += damage; break;
        }
    }

    /// <summary>How well a limb works, 1 whole .. <see cref="MinFunction"/>, and 0 for an arm that is gone or has no power.</summary>
    public readonly float Function(Limb limb)
    {
        float works = limb switch { Limb.ArmL => WorksL, Limb.ArmR => WorksR, _ => 1f };
        if (works <= 0f) return 0f;
        float share = Math.Clamp(Damage(limb) / MathF.Max(1f, MaxDamage), 0f, 1f);
        return MathF.Max(MinFunction, 1f - MathF.Sqrt(share) * (1f - MinFunction)) * works;
    }

    /// <summary>What a limb can do: how whole it is times how much oxygen the blood gives it.</summary>
    public readonly float Effort(Limb limb) => Function(limb) * Availability;

    /// <summary>The weaker leg's function (the body stands on both).</summary>
    public readonly float Legs => MathF.Min(Function(Limb.LegL), Function(Limb.LegR));

    /// <summary>
    /// What the legs together can stand on: mostly the better leg (a body stands, hops and limps on one good leg), some of
    /// the worse. One leg at <see cref="MinFunction"/> and the other whole is about 0.68; both useless is the minimum.
    /// Standing up, collapsing under its own weight and how hard a stumble can fight read this, not <see cref="Legs"/>.
    /// </summary>
    public readonly float StandingLegs
    {
        get
        {
            float l = Function(Limb.LegL), r = Function(Limb.LegR);
            return 0.65f * MathF.Max(l, r) + 0.35f * MathF.Min(l, r);
        }
    }

    /// <summary>How unevenly the legs work (0 even .. 1 one whole and one useless): how badly the body limps.</summary>
    public readonly float Limp => MathF.Abs(Function(Limb.LegL) - Function(Limb.LegR)) / MathF.Max(0.01f, 1f - MinFunction);

    /// <summary>The limb a bone belongs to (by the zone and its .L / .R suffix), or null for the head and trunk.</summary>
    public static Limb? LimbOf(string bone, HitZone zone)
    {
        bool left = bone.EndsWith(".L", StringComparison.Ordinal);
        bool right = bone.EndsWith(".R", StringComparison.Ordinal);
        if (!left && !right) return null;
        return zone switch
        {
            Asswipe.Shared.Prototypes.Physics.HitZone.UpperArm or Asswipe.Shared.Prototypes.Physics.HitZone.LowerArm
                or Asswipe.Shared.Prototypes.Physics.HitZone.Hand => left ? Limb.ArmL : Limb.ArmR,
            Asswipe.Shared.Prototypes.Physics.HitZone.UpperLeg or Asswipe.Shared.Prototypes.Physics.HitZone.LowerLeg
                or Asswipe.Shared.Prototypes.Physics.HitZone.Foot => left ? Limb.LegL : Limb.LegR,
            _ => null
        };
    }

    /// <summary>The limb a bone name belongs to, without a zone (upper_arm/forearm/hand, thigh/shin/foot).</summary>
    public static Limb? LimbOf(string bone)
    {
        bool left = bone.EndsWith(".L", StringComparison.Ordinal);
        bool right = bone.EndsWith(".R", StringComparison.Ordinal);
        if (!left && !right) return null;
        if (bone.Contains("arm", StringComparison.Ordinal) || bone.StartsWith("hand", StringComparison.Ordinal)
            || bone.StartsWith("f_", StringComparison.Ordinal) || bone.StartsWith("thumb", StringComparison.Ordinal))
            return left ? Limb.ArmL : Limb.ArmR;
        if (bone.StartsWith("thigh", StringComparison.Ordinal) || bone.StartsWith("shin", StringComparison.Ordinal)
            || bone.StartsWith("foot", StringComparison.Ordinal) || bone.StartsWith("toe", StringComparison.Ordinal))
            return left ? Limb.LegL : Limb.LegR;
        return null;
    }

    /// <summary>A bone's name without the .L or .R of its side.</summary>
    public static string WithoutSide(string bone) =>
        bone.EndsWith(".L", StringComparison.Ordinal) || bone.EndsWith(".R", StringComparison.Ordinal) ? bone[..^2] : bone;

    /// <summary>The bone in the middle of a limb, for harm that hits all of it.</summary>
    public static string BoneOf(Limb limb) => limb switch { Limb.ArmL => "forearm.L", Limb.ArmR => "forearm.R", Limb.LegL => "shin.L", _ => "shin.R" };

    /// <summary>A limb's function times the pain's motor gain for any entity (1 when it has no limb condition).</summary>
    public static float StrengthOf(Entity e, Limb limb)
    {
        if (!e.IsAlive() || !e.Has<LimbConditionComponent>()) return 1f;
        ref readonly var c = ref e.Get<LimbConditionComponent>();
        return c.Function(limb) * c.MotorGain;
    }

    /// <summary>Muscle for a bone's body (its limb's function times the pain gain; trunk and head: the pain gain).</summary>
    public static float MuscleOf(Entity e, string bone)
    {
        if (!e.IsAlive() || !e.Has<LimbConditionComponent>()) return 1f;
        ref readonly var c = ref e.Get<LimbConditionComponent>();
        return (LimbOf(bone) is { } limb ? c.Function(limb) : 1f) * c.MotorGain;
    }

    /// <summary>Pain gain for any entity (1 when it has no limb condition).</summary>
    public static float GainOf(Entity e) =>
        e.IsAlive() && e.Has<LimbConditionComponent>() ? e.Get<LimbConditionComponent>().MotorGain : 1f;
}

