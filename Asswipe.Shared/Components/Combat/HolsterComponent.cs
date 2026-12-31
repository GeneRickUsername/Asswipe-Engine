
namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Where a character carries the weapons it is not holding (<c>- type: Holster</c>): belt, hip, thigh and back slots,
/// each a socket on a bone. Each slot references its physical storage. Swapping weapons sends the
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

    public HolsterComponent()
    {
        Slots = new List<HolsterSlot>();
        UnarmedGuardZones = false;
    }
}


