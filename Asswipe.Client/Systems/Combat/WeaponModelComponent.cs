namespace Asswipe.Client.Systems.Combat;

/// <summary>Client only: an entity that draws a weapon's skeletal model, and whose state its bones show.</summary>
public struct WeaponModelComponent : IComponent
{
    public string Weapon;
    /// <summary>Who carries it, and the item. Either may be null (a weapon on the floor, the editor's).</summary>
    public Entity Owner;
    public Entity Item;
}
