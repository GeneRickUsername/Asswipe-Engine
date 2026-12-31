namespace Asswipe.Shared.Components.Economy;

/// <summary>On an item: money (<c>- type: Coin</c>), and how many of it are in the stack. Which money, and what one is worth, is its <see cref="WorthComponent"/>.</summary>
public struct CoinComponent : IComponent
{
    public int Count = 1;
    /// <summary>Most in one stack.</summary>
    public int Stack = 50;

    public CoinComponent() { }
}
