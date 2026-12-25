using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Machines;
using Asswipe.Shared.Systems.Economy;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>Works out what each <see cref="PageScreenComponent"/> shows from the picture on its in pin.</summary>
public sealed class PageScreenSystem : EntitySystem
{
    [Dependency] private ChipSystem _chips = default!;
    [Dependency] private ChipDisplaySystem _displays = default!;
    [Dependency] private PdaChipSystem _notes = default!;
    [Dependency] private WorthSystem _worth = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 11; // after the boards

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();
    private readonly List<Entity> _scratch = new();
    private Dictionary<int, ScreenPagePrototype>? _pages;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Screens, (Entity e) => _scratch.Add(e));
        if (_scratch.Count == 0) return;
        _pages ??= Pages();
        foreach (var e in _scratch)
        {
            var on = e.Get<MachineIndicatorComponent>();
            var logic = on.Machine != Entity.Null && on.Machine.IsAlive() && on.Machine.Has<BoardComponent>() ? on.Machine.Get<BoardComponent>().Logic : null;
            ref var screen = ref e.Get<PageScreenComponent>();
            var now = new List<ScreenRow>();
            screen.Typing = false;
            if (logic != null && screen.Hook != null && _displays.On(logic.Level(on.Net)) is { } picture && _pages.TryGetValue(picture.Page, out var page))
            {
                now = ScreenPages.Fill(page, picture.Values, screen.Columns, screen.Rows, (kind, value) => Words(page, kind, value));
                screen.Typing = page.Typing;
            }
            if (!now.SequenceEqual(screen.Shown)) screen.Shown = now; // a new list is how others see that it changed
        }
    }

    private Dictionary<int, ScreenPagePrototype> Pages()
    {
        var pages = new Dictionary<int, ScreenPagePrototype>();
        foreach (var page in Proto.EnumeratePrototypes<ScreenPagePrototype>())
            if (page.Number <= 0 || !pages.TryAdd(page.Number, page)) LogError($"Screen page '{page.ID}' needs a number of its own, not {page.Number}.");
        return pages;
    }

    private string Words(ScreenPagePrototype page, PageValueKind kind, float value) => kind switch
    {
        PageValueKind.Money => _worth.Write(value, page.Money),
        PageValueKind.Note => _notes.TextOf((int)value),
        PageValueKind.Chip => _chips.Numbered((int)value)?.Name ?? "?",
        _ => ""
    };
}
