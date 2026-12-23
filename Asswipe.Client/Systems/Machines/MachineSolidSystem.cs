using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Gives each machine's solid box a Bepu static, so that movement's ground and wall probes and loose things hit it. Runs
/// with MapBrushSystem, before movement.
/// </summary>
public sealed class MachineSolidSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent, TransformComponent>();

    private readonly Dictionary<Entity, (StaticHandle Handle, Silk.NET.Maths.Vector3D<double> Center, Quaternion Rotation, Vector3 Half)> _statics = new();
    private readonly HashSet<Entity> _seen = new();

    public override void Update(float deltaTime)
    {
        _seen.Clear();
        Core.World.Query(in Machines, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            if (!MachineSolid.TryBox(t, m, out var center, out var half)) return;
            _seen.Add(e);
            if (_statics.TryGetValue(e, out var old))
            {
                if (old.Center == center && old.Rotation == t.Rotation && old.Half == half) return;
                _bepu.RemoveStatic(old.Handle);
            }
            var handle = _bepu.AddStaticBox(center, t.Rotation, half * 2f);
            _bepu.SetStaticOwner(handle, e);
            _statics[e] = (handle, center, t.Rotation, half);
        });

        if (_statics.Count > _seen.Count)
            foreach (var e in _statics.Keys.ToList())
                if (!_seen.Contains(e)) Drop(e);
    }

    private void Drop(Entity e)
    {
        if (_statics.Remove(e, out var built)) _bepu.RemoveStatic(built.Handle);
    }

    [Event]
    public void OnMachineDeleted(ref EntityBeforeDeletedEvent ev) => Drop(ev.Entity);
}
