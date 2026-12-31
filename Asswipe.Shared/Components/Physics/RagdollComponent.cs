using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>
/// Gives a rig root (the entity with the skeleton) a ragdoll from a <see cref="RagdollProfilePrototype"/>. Bodies are only
/// created while <see cref="Mode"/> is not <see cref="RagdollMode.Animated"/>; RagdollSystem owns them.
/// </summary>
public struct RagdollComponent : IComponent
{
    public ProtoId<RagdollProfilePrototype> Profile;

    /// <summary>Muscle strength used by <see cref="RagdollMode.Active"/> (0 = limp .. 1 = holds the animated pose firmly).</summary>
    public float Muscle;

    /// <summary>Extra strength of the upright-keeping servo on the root body in Active mode (Overgrowth-style balance), 0..1.</summary>
    public float Balance;

    /// <summary>
    /// Active mode: how much the legs balance the body themselves (0..1): ankle and hip strategies against a push, and
    /// SIMBICON recovery steps once those can't hold it. Works only while <see cref="Balance"/> is on (a knockdown turns
    /// that off, and the body falls instead).
    /// </summary>
    public float Stepping;

    /// <summary>Global multiplier on joint motor torque (heavy armored foes > 1, squishy bugs &lt; 1).</summary>
    public float StrengthScale;

    /// <summary>
    /// Active mode: how hard the root body is pulled onto the animated root (world-space pose matching), 0..1. With the
    /// joint motors this makes a conscious active ragdoll stand and move with its animation; knockdowns drop it to 0.
    /// </summary>
    public float PoseMatch;

    /// <summary>Speed (m/s) a body must lose in one frame against a surface before the impact hurts.</summary>
    public float ImpactThreshold;

    /// <summary>Damage per m/s of impact speed above <see cref="ImpactThreshold"/> (head and neck take 1.5x).</summary>
    public float ImpactDamage;

    /// <summary>
    /// 0 (out cold) .. 1 (awake). Scales muscle and pose matching: an unconscious or dead rig cannot hold its pose.
    /// NerveSystem lowers it with pain; RagdollSystem forces it to 0 when the character's health runs out.
    /// </summary>
    [YamlIgnore] public float Consciousness;

    [YamlIgnore] public RagdollMode Mode;

    /// <summary>0 = pure animation .. 1 = bones fully follow the simulated bodies (ramps on enter/exit).</summary>
    [YamlIgnore] public float PhysicsWeight;

    /// <summary>World position of the simulated pelvis while the whole body is simulated (set by the ragdoll each step;
    /// <see cref="HasRootBody"/> false otherwise). The camera follows it.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> RootBodyPosition;
    [YamlIgnore] public bool HasRootBody;

    /// <summary>Something holds the pelvis (a chair's belt): it follows the character instead of the physics, and the rest of the
    /// body hangs from it. A property, so each side keeps it for itself.</summary>
    [YamlIgnore] public bool HoldRoot { get; set; }

    /// <summary>A limp body that came to rest: physics has put it to sleep, and its bones stay as they are until something wakes it.</summary>
    [YamlIgnore] public bool Asleep;

    /// <summary>Nothing needs to pose this rig: it lies asleep.</summary>
    public readonly bool AtRest => Asleep && Mode == RagdollMode.Limp;

    // Wait until physics has built the body and finished blending. Held roots still need animation.
    public readonly bool PhysicsOwnsPose => AtRest ||
        (Mode == RagdollMode.Limp && HasRootBody && PhysicsWeight >= 1f && !HoldRoot);

    /// <summary>Seconds left before a partial reaction ends (Partial only).</summary>
    [YamlIgnore] public float PartialTimeLeft;

    /// <summary>Seconds spent in the current mode.</summary>
    [YamlIgnore] public float ModeTime;

    /// <summary>Muscle actually applied: none when limp, dead or out cold.</summary>
    public readonly float EffectiveMuscle(bool dead) =>
        dead || Mode == RagdollMode.Limp ? 0f : Math.Clamp(Muscle, 0f, 1f) * ConsciousFactor(Consciousness);

    /// <summary>The share of its muscle a body can use: 1 awake, the unconscious ramp (80% fading to 0%) while out cold.
    /// <see cref="Consciousness"/> holds this share (NerveSystem sets it).</summary>
    public static float ConsciousFactor(float consciousness) => Math.Clamp(consciousness, 0f, 1f);

    public RagdollComponent()
    {
        Profile = default;
        Muscle = 0.6f;
        Balance = 0.5f;
        Stepping = 1f;
        StrengthScale = 1f;
        PoseMatch = 0.7f;
        ImpactThreshold = 8f;
        ImpactDamage = 4f;
        Consciousness = 1f;
        Mode = RagdollMode.Animated;
        PhysicsWeight = 0f;
        Asleep = false;
        PartialTimeLeft = 0f;
        ModeTime = 0f;
    }
}

