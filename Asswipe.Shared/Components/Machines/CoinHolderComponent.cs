using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a control that is a button (<c>- type: CoinHolder</c>): pressing it puts the coins in the operator's hands in it, and
/// pressing it with none gives back what is in it. It tells the board how much it holds, and gives up what the board asks for.
/// </summary>
[NotReplicated]
public struct CoinHolderComponent : IComponent
{
    /// <summary>The net it puts its money on, and the one that says how much to take out of it, once each time that comes up.</summary>
    public string Pin = "coins", Take = "take";
    /// <summary>The build material it takes, each worth 1, and how many fit.</summary>
    public string Material = "Coin";
    public int Most = 50, Coins;

    /// <summary>What a fitted holder's hooks have behind their names. Null while it is loose.</summary>
    [YamlIgnore] public string? Hook { get; set; } = string.Empty;
    /// <summary>What was asked for last: it has to go away before it counts again.</summary>
    [YamlIgnore] public int Asked { get; set; }

    public CoinHolderComponent() { }

    /// <summary>The hook one of its nets is on, or nothing.</summary>
    public readonly string On(string net) => Hook == null || net.Length == 0 ? string.Empty : net + Hook;
}
