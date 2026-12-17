using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Where a character carries the weapons it is not holding (<c>- type: Holster</c>): belt, hip, thigh and back slots,
/// each a socket on a bone. Every loadout weapon that is not in hand is shown stowed in one; swapping weapons sends the
/// drawing hand to the old weapon's slot to put it away, then to the new one's to draw it.
/// </summary>
public struct HolsterComponent : IComponent
{
    public List<HolsterSlot> Slots;

    /// <summary>
    /// Unarmed, the right hand still goes to the active guard zone's guard pose while blocking (the equipped humanoids).
    /// Off, an unarmed guard is left to the pose graph's Atk_Guard key, as for the player, who carries its sword on a
    /// belt (a kit adds this component) but guards with its fists.
    /// </summary>
    public bool UnarmedGuardZones;

    /// <summary>Holster slot index per loadout slot (-1 = carried nowhere visible). Rebuilt when the loadout changes.</summary>
    [YamlIgnore] public int[]? Assigned;
    [YamlIgnore] public int AssignedFor;

    public HolsterComponent()
    {
        Slots = new List<HolsterSlot>();
        UnarmedGuardZones = false;
        Assigned = null;
        AssignedFor = 0;
    }
}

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

    public bool Takes(CombatWeaponPrototype weapon) =>
        (Accepts.Count == 0 || Accepts.Contains(weapon.Kind)) && (!OneHandedOnly || !weapon.TwoHanded);
}
