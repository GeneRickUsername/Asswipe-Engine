using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>
/// A Receiver-style handgun on a character (<c>- type: Firearm</c>): every part of its state is explicit and each
/// handling step is its own input. Lives on the character (the gun in its hand); replicated whole, so a client and the
/// server agree on rounds in the magazine and pouch, the chamber, the slide, the hammer and the safety.
///
/// <para>The server is authoritative. The owning client runs the same FirearmSystem on its predicted character for instant
/// feedback and adopts the server's copy once the server has acknowledged every input that carried a handling step or a
/// trigger press (InputAckComponent), so a step can never be lost or applied twice.</para>
/// </summary>
public struct FirearmComponent : IComponent
{
    // ------------------------------------------------------------------ data (YAML)
    public ProtoId<AmmoPrototype> Ammo;
    public int MagazineCapacity;
    /// <summary>Full spare magazines in the pouch at spawn.</summary>
    public int SpareMagazines;
    /// <summary>Spawn with a round chambered and the hammer cocked (otherwise the first thing to do is rack).</summary>
    public bool StartChambered;

    public float EjectTime;
    public float InsertTime;
    public float RackTime;
    public float SlideStopTime;
    public float SafetyTime;
    public float PressCheckTime;
    public float CockTime;
    /// <summary>Seconds the action takes to cycle after a shot (the trigger is dead meanwhile).</summary>
    public float CycleTime;

    /// <summary>Muzzle climb per shot (radians of aim pitch) and the largest sideways kick (radians of aim yaw).</summary>
    public float RecoilPitch;
    public float RecoilYaw;
    /// <summary>Recoil multiplier while aiming down sights.</summary>
    public float AdsRecoilScale;
    public float Range;

    // ------------------------------------------------------------------ state
    [YamlIgnore] public bool Initialized;
    [YamlIgnore] public FirearmIntent Intent;
    [YamlIgnore] public bool Drawn;
    [YamlIgnore] public bool MagazineInserted;
    [YamlIgnore] public int MagazineRounds;
    /// <summary>Round counts of the magazines in the pouch.</summary>
    [YamlIgnore] public List<int> Pouch;
    [YamlIgnore] public ChamberState Chamber;
    [YamlIgnore] public bool SlideLocked;
    [YamlIgnore] public bool HammerCocked;
    [YamlIgnore] public bool Safety;
    [YamlIgnore] public JamKind Jam;

    [YamlIgnore] public float CycleLeft;
    [YamlIgnore] public FirearmStep Step;
    [YamlIgnore] public float StepTime;
    [YamlIgnore] public float StepLength;

    [YamlIgnore] public int ShotsFired;
    [YamlIgnore] public int DryFires;
    /// <summary>Live rounds thrown out by racking a loaded chamber.</summary>
    [YamlIgnore] public int RoundsEjected;
    /// <summary>Result of the last press check and how long it stays on screen.</summary>
    [YamlIgnore] public ChamberState CheckedChamber;
    [YamlIgnore] public float CheckedTimeLeft;
    /// <summary>A step that was refused (wrong state) and why, for the HUD; cleared by the next accepted step.</summary>
    [YamlIgnore] public string Refused;
    /// <summary>The magazine of this step is an item in the off hand, with <see cref="HandRounds"/> in it: it doesn't come from the pouch or go there.</summary>
    [YamlIgnore] public bool ByHand;
    [YamlIgnore] public int HandRounds;
    /// <summary>The moving parts, when the weapon's definition has a mechanism; null: the plain rules of FirearmMechanics.</summary>
    [YamlIgnore] public MechanismState? Mechanism;

    // Bound to the local gun item before stepping. Never serialize local entity handles.
    internal CartridgeFeed? Feed;
    public readonly IReadOnlyList<Entity> LoadedCartridges => Feed?.Magazine ?? (IReadOnlyList<Entity>)Array.Empty<Entity>();
    public readonly IReadOnlyList<Entity> ChamberedCartridges => Feed?.Chambers ?? Array.Empty<Entity>();

    public FirearmComponent()
    {
        Ammo = "Pistol9mm";
        MagazineCapacity = 15;
        SpareMagazines = 2;
        StartChambered = false;
        EjectTime = 0.3f;
        InsertTime = 0.7f;
        RackTime = 0.5f;
        SlideStopTime = 0.25f;
        SafetyTime = 0.15f;
        PressCheckTime = 0.6f;
        CockTime = 0.3f;
        CycleTime = 0.08f;
        RecoilPitch = 0.05f;
        RecoilYaw = 0.02f;
        AdsRecoilScale = 0.6f;
        Range = 300f;
        Pouch = new List<int>();
        Refused = string.Empty;
    }

    public readonly bool Busy => Step != FirearmStep.None;
    /// <summary>Slide closed on the chamber.</summary>
    public readonly bool InBattery => !SlideLocked && Step is not (FirearmStep.RackSlide or FirearmStep.PressCheck);
    /// <summary>0..1 progress of the current step.</summary>
    public readonly float StepProgress => StepLength > 0f ? Math.Clamp(StepTime / StepLength, 0f, 1f) : 1f;
    public readonly int TotalRounds => (MagazineInserted ? MagazineRounds : 0) + (Chamber == ChamberState.Live ? 1 : 0) + (Pouch?.Sum() ?? 0);
}

