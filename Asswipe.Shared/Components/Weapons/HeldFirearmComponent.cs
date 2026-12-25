
namespace Asswipe.Shared.Components.Weapons;

/// <summary>The gun whose state the character's <see cref="FirearmComponent"/> is, while it is in hand (HeldFirearmSystem).</summary>
public struct HeldFirearmComponent : IComponent
{
    public Entity Item;
}
