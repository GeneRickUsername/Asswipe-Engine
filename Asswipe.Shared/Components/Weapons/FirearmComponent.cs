using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>What sits in the chamber.</summary>
public enum ChamberState : byte
{
    Empty = 0,
    /// <summary>An unfired round: the next hammer fall fires.</summary>
    Live,
    /// <summary>A fired case that did not extract (only after a failed cycle; racking clears it).</summary>
    Spent
}

/// <summary>
/// One deliberate handling action. Each takes <see cref="FirearmComponent"/>'s time for it, during which the trigger and
/// other steps are blocked; its effect lands when it completes (see FirearmMechanics).
/// </summary>
public enum FirearmStep : byte
{
    None = 0,
    /// <summary>Drop the magazine out of the well into the pouch (it keeps its rounds).</summary>
    EjectMagazine,
    /// <summary>Seat the fullest magazine from the pouch (the well must be empty).</summary>
    InsertMagazine,
    /// <summary>Pull the slide fully back and let it go: extracts whatever is chambered, cocks the hammer, feeds the next round.</summary>
    RackSlide,
    /// <summary>Slide stop: releases a locked-back slide (feeding a round), or pulls the slide back and locks it open.</summary>
    SlideStop,
    /// <summary>Thumb safety on/off. On, it blocks the trigger and the slide.</summary>
    ToggleSafety,
    /// <summary>Ease the slide back a little to look into the chamber (changes nothing).</summary>
    PressCheck,
    /// <summary>Thumb the hammer back (the slide must be closed).</summary>
    CockHammer,
}

/// <summary>Controller input for the firearm in hand (edge fields are consumed by FirearmSystem).</summary>
public struct FirearmIntent
{
    /// <summary>The firearm is the weapon in hand (the controller's loadout says so).</summary>
    public bool Drawn;
    /// <summary>Trigger held (finger on it; visuals).</summary>
    public bool Trigger;
    /// <summary>Edge: the trigger was pressed. Semi-automatic: one press, at most one hammer fall.</summary>
    public bool Pull;
    /// <summary>Edge: a handling step to start.</summary>
    public FirearmStep Step;
}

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
