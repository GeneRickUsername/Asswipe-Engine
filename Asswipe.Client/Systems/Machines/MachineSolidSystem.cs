using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Systems.Physics;
using BepuPhysics;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Gives each machine's and chair's solid box a Bepu static, so that movement's ground and wall probes and loose things hit it. Runs
/// with MapBrushSystem, before movement.
/// </summary>
public sealed class MachineSolidSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    private readonly Dictionary<Entity, (StaticHandle Handle, Silk.NET.Maths.Vector3D<double> Center, Quaternion Rotation, Vector3 Half)> _statics = new();
    private readonly HashSet<Entity> _seen = new();

    public override void Update(float deltaTime)
    {
        _seen.Clear();
        MachineSolid.Each(Core.World, (e, center, turn, half) =>
        {
            _seen.Add(e);
            if (_statics.TryGetValue(e, out var old))
            {
                if (old.Center == center && old.Rotation == turn && old.Half == half) return;
                _bepu.RemoveStatic(old.Handle);
            }
            var handle = _bepu.AddStaticBox(center, turn, half * 2f);
            _bepu.SetStaticOwner(handle, e);
            _statics[e] = (handle, center, turn, half);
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
