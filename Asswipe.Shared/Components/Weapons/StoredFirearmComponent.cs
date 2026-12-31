namespace Asswipe.Shared.Components.Weapons;

/// <summary>A gun's state on its item while nobody holds it: a half-empty magazine, a cocked hammer, a bolt locked open.</summary>
public struct StoredFirearmComponent : IComponent
{
    public FirearmComponent State;
}
