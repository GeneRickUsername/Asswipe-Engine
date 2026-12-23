using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Prototypes.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// The chip in a chip printer. Pins: touch, metal (how much there is) and progress (percent) in; page, chip (the number of
/// the picked one), cost, amount (metal, or percent while printing) and print out.
/// </summary>
public sealed class PrinterChipSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;

    private const int Before = 1, Next = 2, Print = 3;

    [Event]
    public void OnPower(Entity<PrinterChipComponent> chip, ref ChipPowerEvent ev)
    {
        if (ev.On) Show(chip.Owner);
    }

    [Event]
    public void OnInput(Entity<PrinterChipComponent> chip, ref ChipInputEvent ev)
    {
        var mind = chip.Owner;
        if (ev.Pin == "touch")
        {
            var all = Proto.EnumeratePrototypes<ChipPrototype>().OrderBy(p => p.Number).ToList();
            int at = Math.Max(0, all.FindIndex(p => p.Number == mind.Get<PrinterChipComponent>().Picked));
            bool idle = ChipSystem.Read(mind, "progress") == 0f;
            if (all.Count > 0 && idle && ev.Code is Before or Next)
                mind.Get<PrinterChipComponent>().Picked = all[(at + (ev.Code == Next ? 1 : all.Count - 1)) % all.Count].Number;
            // Like a finger on a button, it asks for as long as it is touched.
            _chips.Set(mind, "print", idle && ev.Code == Print ? mind.Get<PrinterChipComponent>().Picked : 0);
        }
        Show(mind);
    }

    private void Show(Entity mind)
    {
        ref var printer = ref mind.Get<PrinterChipComponent>();
        var picked = _chips.Numbered(printer.Picked) ?? Proto.EnumeratePrototypes<ChipPrototype>().OrderBy(p => p.Number).FirstOrDefault();
        if (picked == null) return;
        printer.Picked = picked.Number;
        float metal = ChipSystem.Read(mind, "metal"), progress = ChipSystem.Read(mind, "progress");
        _chips.Set(mind, "chip", picked.Number);
        _chips.Set(mind, "cost", picked.Metal);
        _chips.Set(mind, "amount", progress > 0f ? progress : metal);
        _chips.Set(mind, "page", progress > 0f ? printer.BusyPage : metal < picked.Metal ? printer.ShortPage : printer.PickPage);
    }
}
