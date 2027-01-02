using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Systems.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>Makes the trunks of plants that were put down by hand solid. Scattered ones are <see cref="FoliageColliderSystem"/>'s.</summary>
public sealed partial class PlantSolidSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    private readonly record struct Place(string Species, Vector3D<double> At, Quaternion Turn, float Scale, float Radius, float Height);

    private static readonly QueryDescription Plants = new QueryDescription().WithAll<PlantComponent, TransformComponent>();
    private readonly Dictionary<Entity, (Place Place, StaticHandle Handle)> _solid = new();
    private readonly List<(Entity Plant, Place Place)> _moved = [];
    private readonly HashSet<Entity> _seen = [];
    private readonly List<Entity> _stale = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139; // after MapBrushSystem

    public int Count => _solid.Count;

    public override void Update(float deltaTime)
    {
        _moved.Clear();
        _seen.Clear();
        Core.World.Query(in Plants, (Entity e, ref PlantComponent plant, ref TransformComponent transform) =>
        {
            _seen.Add(e);
            var species = Proto.TryIndex<FoliageSpeciesPrototype>(plant.Species);
            bool solid = species is { ColliderKind: FoliageColliderKind.TrunkCapsule };
            var worldAt = transform.WorldMatrix.GetTranslation();
            var place = new Place(plant.Species, worldAt, transform.Rotation, transform.Scale.Y, species?.ColliderRadius ?? 0f, species?.ColliderHeight ?? 0f);
            if (_solid.TryGetValue(e, out var was) ? !solid || was.Place != place : solid) _moved.Add((e, solid ? place : default));
        });
        // Drop statics if PlantComponent was removed from a still-living entity.
        _stale.Clear();
        foreach (var entity in _solid.Keys)
            if (!_seen.Contains(entity)) _stale.Add(entity);
        foreach (var entity in _stale) Drop(entity);

        foreach (var (e, place) in _moved)
        {
            Drop(e);
            if (place.Height <= 0f || place.Scale <= 0f) continue;
            float radius = MathF.Max(0.12f, place.Radius * place.Scale);
            float height = MathF.Max(0.5f, place.Height * place.Scale);
            var middle = place.At + Vector3.Transform(Vector3.UnitY * (height * 0.5f), place.Turn).ToDouble();
            var handle = _physics.Places.AddStatic(middle, place.Turn, _physics.Simulation.Shapes.Add(new Capsule(radius, height)));
            _bepu.SetStaticOwner(handle, e);
            _solid[e] = (place, handle);
        }
    }

    private void Drop(Entity e)
    {
        if (_solid.Remove(e, out var was)) _bepu.RemoveStatic(was.Handle);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => Drop(ev.Entity);
}
