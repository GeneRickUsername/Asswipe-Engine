using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>Puts chips' pictures on their screen pins, and finds the picture behind what arrives at a screen.</summary>
public sealed class ChipDisplaySystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    /// <summary>Pictures are counted from here, so that ordinary levels (a battery, a lever) are never one by accident.</summary>
    private const int First = 1000;

    private static readonly QueryDescription Displays = new QueryDescription().WithAll<ChipDisplayComponent, ChipComponent>();
    private int _next = First;

    /// <summary>Draws a page with these values, on every screen the chip's screen pin is wired to.</summary>
    public void Show(Entity mind, int page, params float[] values)
    {
        if (!mind.Has<ChipDisplayComponent>()) return;
        ref var display = ref mind.Get<ChipDisplayComponent>();
        if (display.Number == 0) display.Number = _next++;
        (display.Page, display.Values) = (page, values);
        _chips.Set(mind, display.Pin, display.Number);
    }

    /// <summary>The picture a level on a wire stands for. None if no running chip sends it.</summary>
    public ChipDisplayComponent? On(float level)
    {
        ChipDisplayComponent? found = null;
        if (level < First) return found;
        Core.World.Query(in Displays, (ref ChipDisplayComponent display, ref ChipComponent chip) =>
        {
            if (chip.Powered && display.Number == level) found = display;
        });
        return found;
    }
}
