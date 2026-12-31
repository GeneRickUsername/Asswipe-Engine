using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>One carry socket on the body.</summary>
public sealed class HolsterSlot
{
    public string Name = "Hip";
    /// <summary>Bone the socket rides on (the hips for belt slots, the chest for the back).</summary>
    public string Bone = "hips";
    /// <summary>Offset from the bone, in the rig's orientation (m): +X left, +Y up, +Z forward.</summary>
    public Vector3 Position;
    /// <summary>Orientation of the stowed weapon's own frame (its +Z = blade / barrel), relative to the rig.</summary>
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>Weapon kinds this slot carries (empty = any).</summary>
    public List<WeaponKind> Accepts = new();
    /// <summary>Belt and hip slots only take one-handed weapons; back slots take two-handed ones too.</summary>
    public bool OneHandedOnly = true;
    /// <summary>Hand that draws from (and returns to) this slot.</summary>
    public string Hand = "hand.R";

    /// <summary>Weapon id this slot is kept for (an inventory put the weapon in a container slot); set at runtime.</summary>
    [YamlIgnore] public string? ReservedFor;
    [YamlIgnore] public Inventory.ContainerSlot Storage = new();

    public bool Takes(CombatWeaponPrototype weapon) =>
        (Accepts.Count == 0 || Accepts.Contains(weapon.Kind)) && (!OneHandedOnly || !weapon.TwoHanded);
}

