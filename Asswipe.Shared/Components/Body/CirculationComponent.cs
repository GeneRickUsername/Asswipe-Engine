using System.Numerics;
using Asswipe.Shared.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Blood and oxygen (<c>- type: Circulation</c>). CirculationSystem bleeds the character from its wounds, pumps with the
/// heart's function, and works out blood oxygen from the pump, the lungs and the blood left. Low oxygen fades
/// consciousness (NerveSystem); starved organs lose health, and the brain at 0% is the one death.
/// </summary>
public struct CirculationComponent : IComponent
{
    /// <summary>Litres.</summary>
    public float MaxBlood;
    /// <summary>Bleeding (litres/s) per point of body damage from an open wound, before its kind's scale.</summary>
    public float BleedPerDamage;
    /// <summary>A piercing wound (a hole) bleeds this much of <see cref="BleedPerDamage"/>: a little.</summary>
    public float PierceBleedScale;
    /// <summary>A slashing wound (a cut along the swing) bleeds this much of <see cref="BleedPerDamage"/>: a lot.</summary>
    public float SlashBleedScale;
    /// <summary>A crushing wound (a bruise) bleeds this little on the outside (litres/s per point of damage)...</summary>
    public float BluntBleedPerDamage;
    /// <summary>...and this much inside (litres/s per point of damage): it pools in the tissue, it does not drip.</summary>
    public float BruiseInternalBleedPerDamage;
    /// <summary>Seconds for a small bleed to clot down to a third. Heavier bleeds clot slower (<see cref="ClotCapacity"/>).</summary>
    public float ClotTime;
    /// <summary>
    /// Bleed rate (litres/s) at which clotting is half as fast as for a trickle: a wound's clotting rate is
    /// (1.1 / <see cref="ClotTime"/>) / (1 + rate / ClotCapacity). Small cuts close quickly, a big gash keeps going.
    /// </summary>
    public float ClotCapacity;
    /// <summary>Blood fraction at which clotting has slowed to half (the clotting factors are bleeding out too).</summary>
    public float ClotFactorBlood;
    /// <summary>
    /// An open wound of at least this much damage (or bleeding at least <see cref="ArterialRate"/> litres/s) has opened an
    /// artery: it spurts with every heartbeat and clots much slower.
    /// </summary>
    public float ArterialDamage;
    public float ArterialRate;
    /// <summary>An arterial bleed's clotting rate is the usual one times this.</summary>
    public float ArterialClotScale;
    /// <summary>
    /// An artery does not close by itself: while the heart beats, an arterial bleed never clots below this (litres/s),
    /// pressed or not. Only a stopped heart lets it run dry.
    /// </summary>
    public float ArterialFloorRate;
    /// <summary>Pressing a wound (<see cref="PressWanted"/>) speeds its clotting by 1 + press × this...</summary>
    public float PressClotBoost;
    /// <summary>...and holds back this much of its flow at full press.</summary>
    public float PressFlowCut;
    /// <summary>The same two for an arterial bleed: pressing slows it, but cannot shut it (see <see cref="ArterialFloorRate"/>).</summary>
    public float PressArterialClotBoost;
    public float PressArterialFlowCut;
    /// <summary>Seconds for the hand to get to the wound and press fully (and to come off it).</summary>
    public float PressRampTime;
    /// <summary>A hand clutching a bleeding wound from pain (NerveSystem) presses it this hard without being asked.</summary>
    public float ClutchPress;
    /// <summary>Blood fraction below which oxygen delivery starts to fall, and at which no blood reaches the organs. Nothing
    /// dies of it directly: the organs starve (<see cref="StarveRate"/>) and the brain is what ends the character.</summary>
    public float FaintBlood;
    public float NoPerfusionBlood;
    /// <summary>
    /// Organ health (points per second) lost per unit of the organ's oxygen demand at a total lack of oxygen (delivery 0),
    /// scaling up from nothing at the oxygen line (20%, divided by Constitution / 1001).
    /// </summary>
    public float StarveRate;
    /// <summary>The oxygen below which organs begin to starve (before Constitution).</summary>
    public float OxygenLine;

    [YamlIgnore] public float Blood;
    /// <summary>Total bleeding (litres/s), outside and inside, as of the last update.</summary>
    [YamlIgnore] public float Bleeding;
    /// <summary>Bleeding into the tissue (bruises, organs hit by blunt force): drains blood, drips nothing.</summary>
    [YamlIgnore] public float InternalBleeding;
    /// <summary>Open bleeds, each clotting at its own rate (most <see cref="MaxBleeds"/>; the smallest merge into the next).</summary>
    [YamlIgnore] public List<Bleed>? Bleeds;
    [YamlIgnore] public int NextBleedId;
    /// <summary>Where the heart is in its beat (cycles, 0..1): arterial bleeds spurt on the beat.</summary>
    [YamlIgnore] public float PulsePhase;
    /// <summary>Blood pressure now relative to a resting full body (0 = none): the heart's pump and the blood left.</summary>
    [YamlIgnore] public float Pressure;
    /// <summary>
    /// Set every frame by whoever has the character press its wound (player input, AI, tests): how hard, 0..1. The
    /// circulation step reads it and clears it, so pressing stops as soon as nobody asks for it.
    /// </summary>
    [YamlIgnore] public float PressWanted;
    /// <summary>How hard the wound is pressed now (ramps toward <see cref="PressWanted"/> over <see cref="PressRampTime"/>).</summary>
    [YamlIgnore] public float Press;
    /// <summary><see cref="Bleed.Id"/> of the wound being pressed, -1 when none (the hand's target for animation).</summary>
    [YamlIgnore] public int PressedBleedId;
    /// <summary>
    /// Oxygen delivered to the tissues (0..1): the blood's saturation times how undiluted it is (oxygenated blood against
    /// everything in the bloodstream, so a body pumped full of chemicals suffocates) and what the heart moves. Everything
    /// else reads this one value: the oxygen knockout roll, organ starvation, healing, limb effort.
    /// </summary>
    [YamlIgnore] public float Oxygen;
    /// <summary>How loaded the blood is with oxygen (0..1): the lungs fill it, the limbs and the body use it.</summary>
    [YamlIgnore] public float Saturation;
    /// <summary>Oxygen the limbs asked of the blood this frame (saturation per second; LimbConditionSystem adds, the
    /// circulation takes it and clears it).</summary>
    [YamlIgnore] public float LimbDraw;
    [YamlIgnore] public float HeartRate;
    [YamlIgnore] public bool Initialized;

    public const int MaxBleeds = 16;

    public readonly float BloodFraction => MaxBlood <= 0f ? 1f : Math.Clamp(Blood / MaxBlood, 0f, 1f);

    public CirculationComponent()
    {
        MaxBlood = 5f;
        BleedPerDamage = 0.002f;
        PierceBleedScale = 0.5f;
        SlashBleedScale = 1.5f;
        BluntBleedPerDamage = 0.00006f;
        BruiseInternalBleedPerDamage = 0.00004f;
        ClotTime = 13f;
        ClotCapacity = 0.06f;
        ClotFactorBlood = 0.6f;
        ArterialDamage = 30f;
        ArterialRate = 0.1f;
        ArterialClotScale = 0.3f;
        ArterialFloorRate = 0.025f;
        PressClotBoost = 3f;
        PressFlowCut = 0.6f;
        PressArterialClotBoost = 1f;
        PressArterialFlowCut = 0.45f;
        PressRampTime = 0.4f;
        ClutchPress = 0.6f;
        FaintBlood = 0.72f;
        NoPerfusionBlood = 0.45f;
        StarveRate = 0.75f;
        OxygenLine = 0.2f;
        Blood = 5f;
        Bleeding = 0f;
        InternalBleeding = 0f;
        Bleeds = null;
        NextBleedId = 0;
        PressWanted = 0f;
        Press = 0f;
        PressedBleedId = -1;
        Oxygen = 1f;
        Saturation = 1f;
        LimbDraw = 0f;
        HeartRate = 70f;
        Initialized = false;
    }
}

/// <summary>
/// One wound bleeding out of the body (<see cref="CirculationComponent.Bleeds"/>). Where it is lives with WoundBleedSystem,
/// which drips <see cref="LostLastStep"/> from it.
/// </summary>
public sealed class Bleed
{
    public int Id;
    public WoundKind Kind;
    /// <summary>Litres/s now.</summary>
    public float Rate;
    /// <summary>Litres it lost in the last circulation step.</summary>
    public float LostLastStep;
    /// <summary>Hit details for whoever shows the wound: the bone, the point (world) and the blow's direction.</summary>
    public string Bone = string.Empty;
    public Silk.NET.Maths.Vector3D<double> Point;
    public Vector3 Direction;
    /// <summary>Which way the cut runs along the skin (slashing; world, unit), zero when unknown.</summary>
    public Vector3 CutAxis;
    public float CutLength;
    /// <summary>An artery is open: it spurts with the heartbeat (WoundBleedSystem shows it as a jet).</summary>
    public bool Arterial;
    /// <summary>How hard a hand presses on it now (0..1): less flow, faster clotting, a weaker jet.</summary>
    public float Press;
    /// <summary>Where it is in its bone's frame, and which way it faces out (set by WoundBleedSystem once it has opened it).</summary>
    public Vector3 Local;
    public Vector3 LocalOut;
    public bool HasLocal;
}
