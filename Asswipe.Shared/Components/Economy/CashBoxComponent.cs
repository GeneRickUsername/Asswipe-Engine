using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Economy;

/// <summary>
/// The box behind a coin holder (<c>- type: CashBox</c>). The coins themselves are in its InventoryGrid. It is locked until
/// its unlock hook is pulsed on the machine's board, and the next pulse locks it again.
/// </summary>
[NotReplicated]
public struct CashBoxComponent : IComponent
{
    /// <summary>The net that unlocks it.</summary>
    public string Unlock = "unlock";
    /// <summary>The level (V) that counts as a pulse.</summary>
    public float Threshold = 1f;
    /// <summary>What is in it at first: entity prototypes of coins, and how many of each.</summary>
    public Dictionary<string, int> Float = new();

    [YamlIgnore] public bool Unlocked { get; set; }
    /// <summary>The net was up last time: it has to go down before it counts again.</summary>
    [YamlIgnore] public bool Pulsed { get; set; }
    /// <summary>Its first coins have been put in.</summary>
    [YamlIgnore] public bool Filled { get; set; }
    /// <summary>What a fitted box's hook has behind its name. Null while it is loose.</summary>
    [YamlIgnore] public string? Hook { get; set; } = string.Empty;

    public CashBoxComponent() { }

    /// <summary>The hook that unlocks it, or nothing.</summary>
    public readonly string UnlockHook => Hook == null || Unlock.Length == 0 ? string.Empty : Unlock + Hook;
}
