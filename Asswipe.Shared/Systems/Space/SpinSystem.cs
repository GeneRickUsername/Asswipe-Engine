using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Works out what is felt of places that move: stations that spin, and ships whose engines run or that stand on something. Whoever
/// falls along with their ship floats. Runs right after
/// <see cref="ShipSystem"/>.
/// </summary>
public sealed class SpinSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Spinning = new QueryDescription().WithAll<SpinComponent>();

    private readonly Dictionary<int, Vector3> _spins = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -194;

    public override void Update(float deltaTime) => Look();

    public void Look()
    {
        var map = _spaces.Map;
        map.Still();
        _spins.Clear();
        foreach (int slot in _ships.Slots)
        {
            // A moon only pulls, and how it goes round isn't felt on it.
            if (_spaces.EntityOf(slot) is var space && space != Entity.Null && space.Has<RailsComponent>() && !space.Get<RailsComponent>().Orbits) continue;
            if (_ships.MotionOf(slot) is { } motion) map.Move(slot, new TurningFrame(motion.Felt, motion.Turning, _ships.Rules.MostFelt, _ships.Rules.MostFall));
        }
        Core.World.Query(in Spinning, (Entity e, ref SpinComponent spin) =>
        {
            int slot = _spaces.SlotOf(e);
            Vector3 rate = spin.TurnsPerMinute * TurningFrame.TurnPerMinute;
            _spins[slot] = rate;
            map.Move(slot, new TurningFrame(_ships.MotionOf(slot)?.Held ?? Vector3.Zero, rate, _ships.Rules.MostFelt, _ships.Rules.MostFall));
        });
    }

    /// <summary>How far a place that spins on its own has turned: from its own axes to those of the stars. A ship's turn is in its <see cref="ShipSystem.Between"/>.</summary>
    public Quaternion TurnOf(int slot)
    {
        if (!_spins.TryGetValue(slot, out var spin) || _ships.Around(slot) >= 0) return Quaternion.Identity;
        float rate = spin.Length();
        if (rate < 1e-6f) return Quaternion.Identity;
        double angle = Core.NetworkMessageManager.Clock.Now.TotalSeconds * rate % Math.Tau;
        return Quaternion.CreateFromAxisAngle(spin / rate, (float)angle);
    }
}
