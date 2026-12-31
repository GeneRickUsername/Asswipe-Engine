namespace Asswipe.Shared.Data.Spills;

/// <summary>Every heap that can be stood on, by grid. The open world's is <see cref="Entity.Null"/>.</summary>
public sealed class PileMap
{
    private readonly Dictionary<Entity, PileSolids> _grids = new();

    public IReadOnlyDictionary<Entity, PileSolids> Grids => _grids;

    public PileSolids Of(Entity grid) => _grids.TryGetValue(grid, out var solids) ? solids : _grids[grid] = new PileSolids();

    public void Remove(Entity grid) => _grids.Remove(grid);
}
