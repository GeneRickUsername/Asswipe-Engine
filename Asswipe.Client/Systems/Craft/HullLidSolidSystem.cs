using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Craft;

/// <summary>Makes the lids of stamped hatches and doors solid while they are shut.</summary>
public sealed class HullLidSolidSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -138; // after CraftMeshSystem

    /// <summary>Opened this far (as a share) nobody bumps into it anymore.</summary>
    private const float Ajar = 0.15f;

    private readonly record struct Place(Vector3D<double> At, Quaternion Turn, Vector3 Size);
    private static readonly QueryDescription Lids = new QueryDescription().WithAll<HullLidComponent, HatchComponent, TransformComponent>();
    private readonly Dictionary<Entity, (Place Place, StaticHandle Handle)> _solid = new();
    private readonly Dictionary<Entity, Place> _shut = new();

    public int Count => _solid.Count;

    public override void Update(float deltaTime)
    {
        _shut.Clear();
        Core.World.Query(in Lids, (Entity e, ref HullLidComponent lid, ref HatchComponent hatch, ref TransformComponent t) =>
        {
            if (hatch.OpenProgress < Ajar) _shut[e] = new Place(t.Position, t.Rotation, hatch.LidSize);
        });
        foreach (var (e, was) in _solid)
        {
            if (_shut.TryGetValue(e, out var now) && now == was.Place) continue;
            _bepu.RemoveStatic(was.Handle);
            _solid.Remove(e);
        }
        foreach (var (e, place) in _shut)
        {
            if (_solid.ContainsKey(e)) continue;
            var handle = _bepu.AddStaticBox(place.At, place.Turn, place.Size);
            _bepu.SetStaticOwner(handle, e);
            _solid[e] = (place, handle);
        }
    }
}
