using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>A chip that keeps notes. Pins: keys and touch in; page, value (how many notes) and note (the number of the one shown) out.</summary>
public sealed class PdaChipSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;

    /// <summary>Buttons on its pages, and the keys that aren't letters.</summary>
    private const int Before = 1, Next = 2, New = 3, Write = 4, Delete = 5, Done = 6, Backspace = 8, Enter = 13;

    private static readonly QueryDescription Chips = new QueryDescription().WithAll<PdaChipComponent>();

    /// <summary>The text of a note, by its number, on whichever chip it is.</summary>
    public string TextOf(int number)
    {
        string text = "";
        Core.World.Query(in Chips, (ref PdaChipComponent chip) => text = chip.Notes.FirstOrDefault(n => n.Number == number)?.Text ?? text);
        return text;
    }

    private int NewNumber()
    {
        int most = 0;
        Core.World.Query(in Chips, (ref PdaChipComponent chip) => { foreach (var note in chip.Notes) most = Math.Max(most, note.Number); });
        return most + 1;
    }

    [Event]
    public void OnPower(Entity<PdaChipComponent> chip, ref ChipPowerEvent ev)
    {
        chip.Owner.Get<PdaChipComponent>().Writing = false;
        if (ev.On) Show(chip.Owner);
    }

    [Event]
    public void OnInput(Entity<PdaChipComponent> chip, ref ChipInputEvent ev)
    {
        if (ev.Code == 0) return;
        ref var pda = ref chip.Owner.Get<PdaChipComponent>();
        if (ev.Pin == "keys") Type(ref pda, ev.Code);
        else if (ev.Pin == "touch") Touch(ref pda, ev.Code);
        else return;
        Show(chip.Owner);
    }

    private void Touch(ref PdaChipComponent pda, int button)
    {
        if (pda.Writing) { if (button == Done) pda.Writing = false; return; }
        int count = pda.Notes.Count;
        switch (button)
        {
            case Before when count > 0: pda.At = (pda.At + count - 1) % count; break;
            case Next when count > 0: pda.At = (pda.At + 1) % count; break;
            case New when count < pda.MostNotes:
                pda.Notes.Add(new Note { Number = NewNumber() });
                (pda.At, pda.Writing) = (count, true);
                break;
            case Write when count > 0: pda.Writing = true; break;
            case Delete when count > 0:
                pda.Notes.RemoveAt(pda.At);
                pda.At = Math.Max(0, Math.Min(pda.At, count - 2));
                break;
        }
    }

    private static void Type(ref PdaChipComponent pda, int key)
    {
        if (!pda.Writing || pda.At >= pda.Notes.Count) return;
        var note = pda.Notes[pda.At];
        if (key == Enter) pda.Writing = false;
        else if (key == Backspace) note.Text = note.Text.Length > 0 ? note.Text[..^1] : "";
        else if (key is >= 32 and <= char.MaxValue && !char.IsSurrogate((char)key) && note.Text.Length < pda.MostLetters) note.Text += (char)key;
    }

    private void Show(Entity mind)
    {
        var pda = mind.Get<PdaChipComponent>();
        _chips.Set(mind, "value", pda.Notes.Count);
        _chips.Set(mind, "note", pda.Notes.Count > 0 ? pda.Notes[pda.At].Number : 0);
        _chips.Set(mind, "page", pda.Notes.Count == 0 ? pda.EmptyPage : pda.Writing ? pda.WritePage : pda.NotePage);
    }
}
