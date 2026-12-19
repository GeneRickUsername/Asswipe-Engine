using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How a weapon works.</summary>
public sealed class WeaponFunction
{
    public WeaponKind Kind = WeaponKind.Firearm;

    // --- Firearms (Receiver-style) ---
    public FirearmActionType Action = FirearmActionType.SemiAuto;
    public FirearmFeedType Feed = FirearmFeedType.DetachableMagazine;
    public FirearmTriggerType Trigger = FirearmTriggerType.SingleAction;
    /// <summary>Rounds the magazine / tube / cylinder holds.</summary>
    public int Capacity = 15;
    public int SpareMagazines = 2;
    public bool ManualSafety = true;
    /// <summary>The slide / bolt locks open on the last round.</summary>
    public bool LockOpenOnEmpty = true;
    public bool StartChambered;
    /// <summary>Seconds the action takes to cycle after a shot.</summary>
    public float CycleTime = 0.08f;
    /// <summary>Recoil on the aim (radians up / sideways per shot).</summary>
    public float RecoilPitch = 0.05f;
    public float RecoilYaw = 0.02f;
    /// <summary>Weapon kick in its own frame (m/s impulse: x right, y up, z forward) and muzzle rise (rad/s impulse) for the view spring.</summary>
    public Vector3 Kick = new(0f, 0.25f, -1.6f);
    public float Rise = 9f;

    // --- Bows ---
    /// <summary>Seconds of draw for a full-power arrow.</summary>
    public float DrawSeconds = 0.6f;
    /// <summary>How far the string comes back at full draw (m).</summary>
    public float DrawLength = 0.55f;

    // --- Thrown / melee ---
    public float ThrowSpeed = 16f;
    public float Reach = 1.3f;
    /// <summary>Shields and parrying weapons: guard arc (degrees, total).</summary>
    public float GuardArcDegrees = 100f;
}

