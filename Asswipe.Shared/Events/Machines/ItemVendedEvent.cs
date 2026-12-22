namespace Asswipe.Shared.Events.Machines;

/// <summary>Broadcast when a vending machine has put an item in its tray (a server makes it replicated).</summary>
public struct ItemVendedEvent
{
    public Arch.Core.Entity Machine, Item;
}
