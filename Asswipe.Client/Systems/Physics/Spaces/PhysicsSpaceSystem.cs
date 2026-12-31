using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics.Spaces;

/// <summary>Owns the local Bepu scenes for active vehicles. No threads or simulations
/// are allocated for sleeping cars or replicas being driven elsewhere.</summary>
public sealed class PhysicsSpaceSystem : EntitySystem, IDisposable
{
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarDriveSystem _drive = default!;
    [Dependency] private WormholeSystem _holes = default!;
    private readonly Dictionary<int, VehicleSpace> _active = [];
    private readonly List<int> _gone = [];
    private readonly List<CollidableReference> _hits = [];
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -195;
    public override void RegisterSystem() => _drive.PrepareContacts = Prepare;

    private CarBody.Contacts? Prepare(int slot, ShipComponent ship, CarSpaceSystem.Build build, float dt)
    {
        if (build.Layout.Boxes.Count == 0 || build.Layout.Mass <= 0f || dt <= 0f) return null;
        var origin = _spaces.Map.Middle(ship.Around) + ship.Position;
        float reach = ship.Hull.Half.Length() + ship.Hull.Center.Length() + (float)ship.Velocity.Length * dt + 0.25f;
        // A chassis straddling a wormhole still needs per-point traversal.
        foreach (var hole in _holes.Open)
            if (WormholeThroat.Holds(hole, origin) || (origin - hole.Near.Center).Length < reach + hole.Radius * 2 + Math.Abs(hole.Raise)) return null;
        var hash = new HashCode();
        foreach (var f in build.Body.Fixtures) hash.Add(HashCode.Combine(f.Size, f.Center, f.Turn));
        int key = hash.ToHashCode();
        if (!_active.TryGetValue(slot, out var local) || local.Build != build || local.Geometry != key)
        {
            local?.Dispose();
            _active[slot] = local = new VehicleSpace(build, key);
        }
        local.Used = true;
        local.Release();
        bool terrain = Borrow(local, origin, reach, Quaternion.Identity);
        // While the planet mesh is streaming, keep procedural ground contacts.
        if (!terrain && Core.Ground is { } ground && ground.Raycast(origin, -Vector3.Transform(Vector3.UnitY, ship.Motion.Rotation.ToFloat()), reach, out _))
        {
            local.Release();
            return null;
        }
        foreach (var link in _ships.LinksAt(origin))
        {
            if (link.Slot == slot || _ships.Inside(link.Slot, slot)) continue;
            if ((origin - link.Center).Length > reach + link.Radius) continue;
            var toLocal = Quaternion.Conjugate(link.To.TurnFloat);
            var there = link.To.Of(origin);
            var velocity = default(BodyVelocity);
            if (_ships.Around(link.Slot) == ship.Around && _ships.MotionOf(link.Slot) is { } other)
            {
                velocity.Linear = _ships.VelocityAt(link.Slot, there);
                velocity.Angular = Vector3.Transform(other.Turning, toLocal);
            }
            Borrow(local, there, reach, toLocal, velocity, link.Slot);
        }
        return local.Step;
    }

    private bool Borrow(VehicleSpace local, Vector3D<double> center, float reach, Quaternion toLocal, BodyVelocity motion = default, int slot = 0)
    {
        var sim = _physics.Simulation;
        var at = _physics.Places.In(center);
        PhysicsOverlap.Find(sim, at, new Vector3(reach), _hits);
        bool mesh = false;
        foreach (var hit in _hits)
        {
            if (hit.Mobility != CollidableMobility.Static) continue;
            sim.Statics.GetDescription(hit.StaticHandle, out var description);
            var pose = description.Pose;
            mesh |= description.Shape.Type == Mesh.Id;
            var offset = Vector3.Transform(pose.Position - at, toLocal);
            local.Borrow(sim.Shapes, description.Shape, new RigidPose(offset, Quaternion.Normalize(toLocal * pose.Orientation)),
                new BodyVelocity(motion.Linear + Vector3.Cross(motion.Angular, offset), motion.Angular), slot);
        }
        return mesh;
    }

    public override void Update(float deltaTime)
    {
        _gone.Clear();
        foreach (var (slot, scene) in _active)
        {
            if (!scene.Used) { scene.Dispose(); _gone.Add(slot); continue; }
            scene.Release();
            scene.Used = false;
        }
        foreach (int slot in _gone) _active.Remove(slot);
    }

    public void Dispose()
    {
        _drive.PrepareContacts = null;
        foreach (var scene in _active.Values) scene.Dispose();
        _active.Clear();
    }
}
