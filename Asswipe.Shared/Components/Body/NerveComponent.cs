using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>Which hands hold a wound.</summary>
[Flags]
public enum ClutchHands : byte { None = 0, Left = 1, Right = 2, Both = Left | Right }

/// <summary>
/// Pain and consciousness (<c>- type: Nerve</c>). NerveSystem turns damage into pain, pain and blood oxygen into
/// consciousness (which scales ragdoll muscle), and drives the reactions: clutching the wound, dropping into a ragdoll when
/// the pain passes <see cref="RagdollPain"/>, collapsing and curling up past <see cref="MassivePain"/>, and getting back up
/// once it eases.
/// </summary>
public struct NerveComponent : IComponent
{
    /// <summary>Pain per point of body damage (before the zone's sensitivity).</summary>
    public float Sensitivity;
    /// <summary>Pain lost per second (plus <see cref="PainFade"/> of the current pain).</summary>
    public float PainDecay;
    public float PainFade;
    /// <summary>Pain that starts a one-handed clutch.</summary>
    public float ClutchPain;
    /// <summary>Body damage in one hit (or pain) that makes it a two-handed clutch.</summary>
    public float TwoHandDamage;
    /// <summary>Pain above which the character drops into a ragdoll.</summary>
    public float RagdollPain;
    /// <summary>Pain above which it collapses and curls up clutching with both hands.</summary>
    public float MassivePain;
    /// <summary>A downed character stays down until the pain is below this.</summary>
    public float RecoverPain;
    /// <summary>Pain at which consciousness starts to fade, and where it blacks out.</summary>
    public float FaintPain;
    public float BlackoutPain;

    [YamlIgnore] public float Pain;
    [YamlIgnore] public float Consciousness;
    /// <summary>Concussion from brain damage and head impacts, 0..1 (decays).</summary>
    [YamlIgnore] public float Daze;
    /// <summary>
    /// How dazed or fading the character is on its feet, 0..1 (DazedSystem: concussion, a knockout it is coming round
    /// from, consciousness fading). At <c>DazedSystem.DazedAt</c> and over it can't fight or steer: it looks about and
    /// wanders where its feet take it.
    /// </summary>
    [YamlIgnore] public float Dazed;
    /// <summary>Seconds left of coming round after being knocked out cold (DazedSystem).</summary>
    [YamlIgnore] public float Groggy;
    [YamlIgnore] public bool Down;
    [YamlIgnore] public bool Collapsed;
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
        Sensitivity = 1f;
        PainDecay = 2f;
        PainFade = 0.12f;
        ClutchPain = 6f;
        TwoHandDamage = 22f;
        RagdollPain = 60f;
        MassivePain = 105f;
        RecoverPain = 35f;
        FaintPain = 90f;
        BlackoutPain = 170f;
        Pain = 0f;
        Consciousness = 1f;
        Daze = 0f;
        Down = false;
        Collapsed = false;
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
