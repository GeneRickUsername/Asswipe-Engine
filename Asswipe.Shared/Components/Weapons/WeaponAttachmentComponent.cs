using System.Numerics;

namespace Asswipe.Shared.Components.Weapons;

public enum WeaponAttachmentKind
{
    None,
    Suppressor,
    Optic,
    Sling,
    Bayonet
}

/// <summary>
/// A modular weapon attachment (suppressor, magnifying light-bending scope, rifle sling, bayonet) that mounts onto a
/// matching socket on a <see cref="Asswipe.Shared.Prototypes.Combat.WeaponDefinitionPrototype"/> (e.g. Muzzle, Optic,
/// Sling, Bayonet).
/// </summary>
public struct WeaponAttachmentComponent : IComponent
{
    public WeaponAttachmentKind Kind;
    /// <summary>Weapon socket name this attachment mounts to ("Muzzle", "Optic", "Sling", "Bayonet").</summary>
    public string Socket;
    /// <summary>Optional list of compatible weapon IDs (e.g. ["M16"], ["M1911"]). Empty = any weapon with Socket.</summary>
    public List<string> CompatibleWeapons;

    /// <summary>Gunshot audio volume multiplier when mounted (e.g. 0.22 for a suppressor).</summary>
    public float NoiseMultiplier;
    /// <summary>Muzzle flash intensity multiplier (e.g. 0.15 for a suppressor).</summary>
    public float MuzzleFlashMultiplier;
    /// <summary>Recoil impulse multiplier (e.g. 0.85 for a suppressor).</summary>
    public float RecoilMultiplier;

    /// <summary>Optical magnification factor for scopes (e.g. 2.0 for pistol scope, 4.0 for rifle scope).</summary>
    public float Magnification;
    /// <summary>Inner ocular tube radius (m) used to size procedural ballistic/mil-dot reticle ticks.</summary>
    public float TubeRadiusM;
    /// <summary>Optical axis Y offset (m) above the mounting rail.</summary>
    public float OpticalAxisY;
    /// <summary>Local Z offset (m) inside the scope tube where the etched reticle plane sits.</summary>
    public float ReticleZOffset;
    /// <summary>Optical focal length (m) controlling angular mil-dot / BDC tick spacing.</summary>
    public float FocalLengthM;

    /// <summary>Local mount offset relative to the weapon socket.</summary>
    public Vector3 Offset;
    /// <summary>Local mount rotation relative to the weapon socket.</summary>
    public Quaternion Rotation;

    public WeaponAttachmentComponent()
    {
        Kind = WeaponAttachmentKind.None;
        Socket = string.Empty;
        CompatibleWeapons = new List<string>();
        NoiseMultiplier = 1f;
        MuzzleFlashMultiplier = 1f;
        RecoilMultiplier = 1f;
        Magnification = 1f;
        TubeRadiusM = 0.015f;
        OpticalAxisY = 0.025f;
        ReticleZOffset = -0.06f;
        FocalLengthM = 0.085f;
        Offset = Vector3.Zero;
        Rotation = Quaternion.Identity;
    }

    public readonly bool Fits(string weaponId) =>
        CompatibleWeapons == null || CompatibleWeapons.Count == 0 || CompatibleWeapons.Contains(weaponId);
}
