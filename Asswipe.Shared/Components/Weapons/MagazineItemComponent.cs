using System.Numerics;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>
/// On an item (<c>- type: MagazineItem</c>): a magazine or a speedloader that is carried by itself. Held, it lies in the hand just as the
/// hand has it at the weapon's MagazineGrip socket, so it goes into the weapon without a jump.
/// </summary>
public struct MagazineItemComponent : IComponent
{
    /// <summary>The weapon definition it fits.</summary>
    public string Weapon;
    public int Rounds;
    /// <summary>The middle of its model in the weapon's frame, when it is in the weapon.</summary>
    public Vector3 Center;

    public MagazineItemComponent() => Weapon = string.Empty;
}
