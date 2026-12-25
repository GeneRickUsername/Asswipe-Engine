using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// The chip in a vending machine. Pins: coins (the money in it), price and left (of what is picked) and keys in; screen,
/// pick (the typed number), take (money) and vend (a number) out. Its pages get the number, its price, and the money.
/// </summary>
public sealed class VendingChipSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private ChipDisplaySystem _display = default!;

    /// <summary>The keys that aren't digits.</summary>
    private const int Backspace = 8, Enter = 13;

    [Event]
    public void OnPower(Entity<VendingChipComponent> chip, ref ChipPowerEvent ev)
    {
        ref var vending = ref chip.Owner.Get<VendingChipComponent>();
        (vending.Typed, vending.Answer) = (0, 0);
        if (ev.On) Show(chip.Owner);
    }

    [Event]
    public void OnInput(Entity<VendingChipComponent> chip, ref ChipInputEvent ev)
    {
        var mind = chip.Owner;
        ref var vending = ref mind.Get<VendingChipComponent>();
        if (ev.Pin == "keys")
        {
            // It asks for as long as the key is down, so that each sale is one pulse.
            _chips.Set(mind, "take", 0f);
            _chips.Set(mind, "vend", 0f);
            if (ev.Code is >= '0' and <= '9') Digit(ref vending, ev.Code - '0');
            else if (ev.Code == Backspace) (vending.Typed, vending.Answer) = (vending.Answer != 0 ? 0 : vending.Typed / 10, 0);
            else if (ev.Code == Enter && vending.Typed > 0) Buy(mind, ref vending);
            _chips.Set(mind, "pick", vending.Typed);
        }
        else if (ev.Pin == "coins" && ev.Value > ev.Previous) vending.Answer = 0; // more money: ask again
        Show(mind);
    }

    /// <summary>After an answer, or when there is no room for another digit, a new number starts.</summary>
    private static void Digit(ref VendingChipComponent vending, int digit)
    {
        bool full = vending.Typed >= MathF.Pow(10f, vending.MostDigits - 1);
        vending.Typed = (vending.Answer != 0 || full ? 0 : vending.Typed * 10) + digit;
        vending.Answer = 0;
    }

    private void Buy(Entity mind, ref VendingChipComponent vending)
    {
        float price = ChipSystem.Read(mind, "price");
        vending.Answer = price <= 0f ? vending.WrongPage
            : ChipSystem.Read(mind, "left") < 1f ? vending.EmptyPage
            : ChipSystem.Read(mind, "coins") < price ? vending.ShortPage
            : vending.SoldPage;
        if (vending.Answer != vending.SoldPage) return;
        _chips.Set(mind, "take", price);
        _chips.Set(mind, "vend", vending.Typed);
        vending.Typed = 0;
    }

    private void Show(Entity mind)
    {
        var vending = mind.Get<VendingChipComponent>();
        float price = ChipSystem.Read(mind, "price");
        int page = vending.Answer != 0 ? vending.Answer : vending.Typed == 0 ? vending.IdlePage : price > 0f ? vending.PickPage : vending.TypePage;
        _display.Show(mind, page, vending.Typed, price, ChipSystem.Read(mind, "coins"));
    }
}
