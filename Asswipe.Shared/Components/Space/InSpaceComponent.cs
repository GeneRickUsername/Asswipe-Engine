namespace Asswipe.Shared.Components.Space;

/// <summary>Says which space something belongs to when it can't be told from where it is: a planet's middle lies far below its
/// ground, among other spaces.</summary>
public struct InSpaceComponent : IComponent
{
    public int Slot;
}
