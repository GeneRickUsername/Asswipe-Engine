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
    public string Ammo;
    internal List<Entity>? Contents;
    public readonly IReadOnlyList<Entity> Cartridges => Contents ?? (IReadOnlyList<Entity>)Array.Empty<Entity>();
    /// <summary>The middle of its model in the weapon's frame, when it is in the weapon.</summary>
    public Vector3 Center;

    public static void Offer(Entity magazine, in FirearmComponent firearm)
    {
        if (firearm.Feed != null) firearm.Feed.Incoming = magazine;
    }

    internal List<Entity> Take()
    {
        var rounds = Contents ?? [];
        Contents = [];
        Rounds = 0;
        return rounds;
    }

    public void Receive(in FirearmComponent firearm)
    {
        if (firearm.Feed is not { Removed: { } contents } feed) return;
        Contents = contents;
        Rounds = contents.Count;
        feed.Removed = null;
    }

    public MagazineItemComponent() => Weapon = Ammo = string.Empty;
}
