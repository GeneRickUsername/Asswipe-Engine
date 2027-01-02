using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Craft;

/// <summary>
/// Gives every hatch and door that is stamped into a hull (<see cref="CraftMeshData.Lids"/>) a lid that opens, and keeps it in its
/// place while the hull moves or is edited.
/// </summary>
public sealed class HullLidSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -70; // before CraftInteriorSystem, which counts what is open

    /// <summary>How far from a lid (m) someone ends up who climbs through it.</summary>
    private const float Beyond = 0.85f, DoorStep = 0.05f;
    private const float HatchOpens = 108f, DoorOpens = 100f;

    private static readonly QueryDescription Hulls = new QueryDescription().WithAll<HullCageComponent, TransformComponent>();
    private readonly record struct Place(Vector3D<double> At, Quaternion Turn, Vector3 Scale, int Revision);
    private readonly Dictionary<(Entity Hull, int Key), (Entity Lid, Place Place)> _lids = new();
    private readonly HashSet<(Entity, int)> _seen = [];
    private readonly List<Entity> _hulls = [];

    public int Count => _lids.Count;

    public override void Update(float deltaTime)
    {
        _hulls.Clear();
        _seen.Clear();
        Core.World.Query(in Hulls, (Entity e, ref HullCageComponent hull) =>
        {
            // One that isn't solid is a picture of where a part would go.
            if (hull.Collide && CraftDesign.ResolveHull(ref hull) is { Stamps.Count: > 0 }) _hulls.Add(e);
        });
        foreach (var hull in _hulls)
        {
            var cage = hull.Get<HullCageComponent>().Cage!;
            var t = hull.Get<TransformComponent>();
            var place = new Place(t.Position, t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity, t.Scale == default ? Vector3.One : t.Scale, cage.Revision);
            foreach (var lid in HullCageMesher.SharedMesh(cage).Lids)
            {
                var key = (hull, lid.Key);
                _seen.Add(key);
                bool known = _lids.TryGetValue(key, out var was) && was.Lid.IsAlive();
                if (known && was.Place == place) continue;
                var made = known ? was.Lid : Make(hull, lid);
                Set(made, lid, place);
                _lids[key] = (made, place);
            }
        }
        foreach (var (key, was) in _lids)
        {
            if (_seen.Contains(key)) continue;
            if (was.Lid.IsAlive()) DespawnEntity(was.Lid);
            _lids.Remove(key);
        }
    }

    private Entity Make(Entity hull, in CraftLid lid)
    {
        var made = SpawnEntity();
        AddComponent(made, new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
        AddComponent(made, new HatchComponent { Tag = $"HullStamp_{lid.Key}", OutsidePoint = Vector3.UnitY, InsidePoint = -Vector3.UnitY });
        AddComponent(made, new HullLidComponent { Hull = hull, Key = lid.Key });
        return made;
    }

    private static void Set(Entity made, in CraftLid lid, in Place place)
    {
        ref var t = ref made.Get<TransformComponent>();
        t.Position = place.At + Vector3.Transform(lid.Center * place.Scale, place.Turn).ToDouble();
        t.Rotation = Quaternion.Normalize(place.Turn * CraftInteriorSystem.BuildFaceOrientation(lid.Normal, lid.Across));
        t.WorldMatrix = t.LocalMatrix;
        made.Get<HullLidComponent>().IntoHull = lid.IntoHull;

        // In the lid's own space it faces y, and its hinge is along x at the back.
        ref var hatch = ref made.Get<HatchComponent>();
        var along = Vector3.Abs(place.Scale);
        float scale = (along.X + along.Y + along.Z) / 3f;
        hatch.LidSize = new Vector3(lid.Width, MathF.Max(0.02f, lid.ThicknessMm * 0.001f), lid.Length) * scale;
        hatch.LidPivot = new Vector3(0f, 0f, -hatch.LidSize.Z * 0.5f);
        hatch.HingeAxis = Vector3.UnitX;
        hatch.ArmorThicknessMm = lid.ThicknessMm;
        hatch.OpenAngleDeg = lid.IsDoor ? DoorOpens : HatchOpens;
        (hatch.IsDoor, hatch.SupportsTurnedOut) = (lid.IsDoor, !lid.IsDoor);
        // Through a door people walk on the floor. x is up in it.
        float foot = lid.IsDoor ? -hatch.LidSize.X * 0.5f + DoorStep : 0f;
        hatch.OutsidePoint = new Vector3(foot, Beyond, 0f);
        hatch.InsidePoint = new Vector3(foot, -Beyond, 0f);
        hatch.TurnedOutPoint = new Vector3(0f, Beyond * 0.5f, 0f);
    }
}
