namespace Asswipe.Shared.Components.Weapons;

/// <summary>
/// Attached to a magazine child entity (linked via hierarchy / ChildComponent).
/// </summary>
public struct WeaponMagazineComponent : IComponent
{
    public int MagazineTypeId;
    public int CurrentRounds;
    public int MaxCapacity;
    public int DefaultAmmoProfileId;
    public bool IsSpringHealthy;
}