using System.Numerics;
using Arch.Core.Extensions;
using YamlDotNet.Serialization;
using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Pain and consciousness (<c>- type: Nerve</c>). A hit whose damage is over Constitution Ã— 0.02 rolls
/// (<see cref="Asswipe.Shared.Combat.PainRule"/>): the body is then in pain for a while, or knocked out. Low blood oxygen
/// rolls too (every 10 s). There is no pain scale, only the three states: no pain, in pain (<see cref="PainLeft"/> seconds
/// left), unconscious (<see cref="UnconsciousLeft"/> seconds left). NerveSystem keeps the timers and drives the reactions:
/// the hands hold the hurt place while in pain, the muscle fades a little in pain (then the body goes down) and
/// fades out unconscious, and a body that falls stays down
/// until both are over.
/// </summary>
public struct NerveComponent : IComponent
{
    /// <summary>Body damage in one hit that makes it a two-handed clutch.</summary>
    public float TwoHandDamage;

    /// <summary>Seconds of pain left (0 = no pain). A new result only lengthens it.</summary>
    [YamlIgnore] public float PainLeft;
    /// <summary>Seconds of being knocked out left.</summary>
    [YamlIgnore] public float UnconsciousLeft;
    /// <summary>Seconds spent knocked out: the muscle ramps down over the first Constitution x 0.01 of them.</summary>
    [YamlIgnore] public float UnconsciousElapsed;
    /// <summary>Seconds this pain takes to make the body give out (shorter the worse it is).</summary>
    [YamlIgnore] public float PainFadeSeconds;
    /// <summary>How far the pain has worn the body down, 0..1; at 1 it goes down.</summary>
    [YamlIgnore] public float PainWeakness;
    [YamlIgnore] public readonly bool PainGivenOut => InPain && PainWeakness >= 1f;
    /// <summary>Damage worth of pain from sources that are not hits (a fluid that hurts); NerveSystem rolls it as one blow.</summary>
    [YamlIgnore] public float PendingPain;
    /// <summary>Seconds to the next oxygen roll while the oxygen is under its line.</summary>
    [YamlIgnore] public float OxygenTimer;
    /// <summary>This body's dice (every machine rolls the same numbers once the server sets the seed).</summary>
    [YamlIgnore] public SharedRandom Random;

    /// <summary>Movement and limb speed multipliers (1 = unhurt): in pain 0.8 and 0.5, times the brain's integrity (no
    /// minimum). They multiply with each other and with every other speed factor. Set by NerveSystem.</summary>
    [YamlIgnore] public float MoveScale;
    /// <summary>Pain shock (0..1): the share the organs' efficiency drops by while in pain (NerveSystem sets it; each organ
    /// is hit by its own sensitivity). Not a pain scale: it is on while the body is in pain and off otherwise.</summary>
    [YamlIgnore] public float Shock;
    [YamlIgnore] public float LimbSpeedScale;

    public static float MoveScaleOf(Entity e) => e.IsAlive() && e.Has<NerveComponent>() ? e.Get<NerveComponent>().MoveScale : 1f;
    public static float LimbSpeedScaleOf(Entity e) => e.IsAlive() && e.Has<NerveComponent>() ? e.Get<NerveComponent>().LimbSpeedScale : 1f;

    [YamlIgnore] public readonly bool InPain => PainLeft > 0f;
    [YamlIgnore] public readonly bool Unconscious => UnconsciousLeft > 0f;
    /// <summary>1 awake, 0 knocked out (readers that only want to know whether it is awake).</summary>
    [YamlIgnore] public float Consciousness;
    [YamlIgnore] public float Daze;
    /// <summary>
    /// How dazed or fading the character is on its feet, 0..1 (DazedSystem: concussion, a knockout it is coming round
    /// from, consciousness fading). At <c>DazedSystem.DazedAt</c> and over it can't fight or steer: it looks about and
    /// wanders where its feet take it.
    /// </summary>
    [YamlIgnore] public float Dazed;
    /// <summary>Too dazed to fight or steer (DazedSystem).</summary>
    [YamlIgnore] public bool DazedOut;
    /// <summary>Seconds left of coming round after being knocked out cold (DazedSystem).</summary>
    [YamlIgnore] public float Groggy;
    [YamlIgnore] public bool Down;
    /// <summary>Seconds left of a requested ragdoll (on demand).</summary>
    [YamlIgnore] public float ForcedDown;

    [YamlIgnore] public ClutchHands Clutch;
    [YamlIgnore] public string ClutchBone;
    /// <summary>Wound point and outward normal in the clutched bone's frame.</summary>
    [YamlIgnore] public Vector3 ClutchPoint;
    [YamlIgnore] public Vector3 ClutchNormal;
    [YamlIgnore] public float ClutchHold;
    [YamlIgnore] public float ClutchWeight;
    /// <summary>The wound held before the latest one: the hands slide from it to the new wound over the blend (0..1).</summary>
    [YamlIgnore] public ClutchHands PrevClutch;
    [YamlIgnore] public string PrevClutchBone;
    [YamlIgnore] public Vector3 PrevClutchPoint;
    [YamlIgnore] public Vector3 PrevClutchNormal;
    [YamlIgnore] public float ClutchBlend;
    /// <summary>The clutch is a chosen press on a bleeding wound (CirculationSystem.PressWound): it holds without pain.</summary>
    [YamlIgnore] public bool ClutchPressing;
    /// <summary>The clutch came from a press (and is still on, or fading out): it owns the arms over every combat layer.</summary>
    [YamlIgnore] public bool ClutchFromPress;

    public NerveComponent()
    {
        TwoHandDamage = 22f;
        Consciousness = 1f;
        MoveScale = 1f;
        LimbSpeedScale = 1f;
        Daze = 0f;
        Down = false;
        ForcedDown = 0f;
        Clutch = ClutchHands.None;
        ClutchBone = string.Empty;
        ClutchPoint = Vector3.Zero;
        ClutchNormal = Vector3.UnitZ;
        ClutchHold = 0f;
        ClutchWeight = 0f;
        PrevClutch = ClutchHands.None;
        PrevClutchBone = string.Empty;
        PrevClutchPoint = Vector3.Zero;
        PrevClutchNormal = Vector3.UnitZ;
        ClutchBlend = 1f;
    }
}

