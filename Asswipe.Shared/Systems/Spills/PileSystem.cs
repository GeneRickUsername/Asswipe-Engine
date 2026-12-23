using Arch.Core.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Spills;

/// <summary>
/// Makes heaps of powder solid (<see cref="Core.Piles"/>), wherever bodies move: on the server, and on every client from
/// what the server told it.
/// </summary>
public sealed class PileSystem : EntitySystem
{
    [Dependency] private SpillSystem _spills = default!;

    /// <summary>Powder in one cell. The floor under it is 0..1 m up in the cell.</summary>
    public readonly record struct Heap(Entity Grid, BlockCell Cell, float Floor, double Powder);

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -137; // after the spills have moved and tools have worked

    /// <summary>What another machine says is there. Null, or returning null: this one runs the world itself.</summary>
    public Func<IEnumerable<Heap>?>? Told { get; set; }

    private float _waiting;

    public override void Update(float deltaTime)
    {
        var rules = _spills.Rules;
        float step = Math.Clamp(rules.PileStep, 0.01f, 1f), seconds = step / MathF.Max(0.1f, rules.PileRise);
        if ((_waiting += deltaTime) < seconds) return;
        _waiting = MathF.Min(_waiting - seconds, seconds);

        foreach (var heap in Told?.Invoke() ?? Own())
            if (heap.Powder >= step * SpillMap.LitresPerCell * 0.5) Core.Piles.Of(heap.Grid).Want(heap.Cell, heap.Floor, heap.Powder, step);
        foreach (var (grid, solids) in Core.Piles.Grids.ToList())
        {
            solids.Step(step);
            if (solids.Piles.Count == 0 || (grid != Entity.Null && (!SkeletonHierarchy.IsAlive(grid) || !grid.Has<TransformComponent>()))) Core.Piles.Remove(grid);
        }
    }

    private IEnumerable<Heap> Own()
    {
        foreach (var (grid, map) in _spills.All())
            foreach (var patch in map.Patches)
                if (map.Lies(patch)) yield return new Heap(grid, patch.Cell, patch.At.Y, map.Powder(patch));
    }
}
