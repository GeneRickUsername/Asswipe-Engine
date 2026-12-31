using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Spills;

/// <summary>Keeps a static box in the physics world for each heap of powder that can be stood on.</summary>
public sealed class PileColliderSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -136;

    private sealed class Built(PileSolids of)
    {
        public readonly PileSolids Of = of;
        public int Revision = -1;
        public (Silk.NET.Maths.Vector3D<double> Position, Quaternion Rotation) Place;
        public readonly List<StaticHandle> Boxes = new();
    }

    private readonly Dictionary<Entity, Built> _built = new();

    /// <summary>Boxes there are now (tests).</summary>
    public int Count => _built.Values.Sum(b => b.Boxes.Count);

    public override void Update(float deltaTime)
    {
        foreach (var (grid, built) in _built.ToList())
        {
            if (Core.Piles.Grids.TryGetValue(grid, out var now) && now == built.Of) continue;
            Drop(built);
            _built.Remove(grid);
        }
        foreach (var (grid, solids) in Core.Piles.Grids)
        {
            var place = (Position: Silk.NET.Maths.Vector3D<double>.Zero, Rotation: Quaternion.Identity);
            if (grid != Entity.Null)
            {
                if (!SkeletonHierarchy.IsAlive(grid) || !grid.Has<TransformComponent>()) continue;
                var t = grid.Get<TransformComponent>();
                place = (t.Position, Quaternion.Normalize(t.Rotation));
            }
            if (!_built.TryGetValue(grid, out var built)) _built[grid] = built = new Built(solids);
            if (built.Revision == solids.Revision && built.Place == place) continue;
            Drop(built);
            (built.Revision, built.Place) = (solids.Revision, place);
            foreach (var (cell, pile) in solids.Piles)
            {
                Vector3 center = cell.Corner + new Vector3(0.5f, (pile.Floor + pile.Top) * 0.5f, 0.5f);
                var box = _bepu.AddStaticBox(place.Position + Vector3.Transform(center, place.Rotation).ToDouble(), place.Rotation, new Vector3(1f, pile.Top - pile.Floor, 1f));
                _bepu.MarkPile(box);
                if (grid != Entity.Null) _bepu.SetStaticOwner(box, grid);
                built.Boxes.Add(box);
            }
        }
    }

    private void Drop(Built built)
    {
        foreach (var box in built.Boxes) _bepu.RemoveStatic(box);
        built.Boxes.Clear();
    }
}
