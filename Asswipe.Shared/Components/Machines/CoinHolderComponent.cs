using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a control that is a button (<c>- type: CoinHolder</c>): pressing it puts the coins in the operator's hands in it, and
/// pressing it with none gives back what wasn't spent. It tells the board how much that is, and what the board takes stays in
/// the <see cref="Economy.CashBoxComponent"/> behind it.
/// </summary>
[NotReplicated]
public struct CoinHolderComponent : IComponent
{
    /// <summary>The net it puts its money on, and the one that says how much to take out of it, once each time that comes up.</summary>
    public string Pin = "coins", Take = "take";
    /// <summary>The only money it takes, and the one its nets count in.</summary>
    public ProtoId<MoneyPrototype> Money;
    /// <summary>What was put in and is neither spent nor given back.</summary>
    [YamlIgnore] public float Credit { get; set; }

    /// <summary>What a fitted holder's hooks have behind their names. Null while it is loose.</summary>
    [YamlIgnore] public string? Hook { get; set; } = string.Empty;
    /// <summary>What was asked for last: it has to go away before it counts again.</summary>
    [YamlIgnore] public float Asked { get; set; }

    public CoinHolderComponent() { }

    /// <summary>The hook one of its nets is on, or nothing.</summary>
    public readonly string On(string net) => Hook == null || net.Length == 0 ? string.Empty : net + Hook;
}
