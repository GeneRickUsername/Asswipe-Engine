using System.Numerics;
using Asswipe.Client.Systems.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Space;

/// <summary>
/// Finds hulls that slide along something: ones that move with something solid right beside them. A few times a second is enough,
/// and it raises <see cref="ShipScrapeEvent"/> each time.
///
/// PostPhysics / 48: the ships have moved, and the sounds come after.
/// </summary>
public sealed class ShipScrapeSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 48;

    private readonly List<ShipScrapeEvent> _scrapes = [];
    private float _wait;

    public override void Update(float deltaTime)
    {
        if ((_wait -= deltaTime) > 0f) return;
        _wait = _impacts.Rules.ScrapeLook;
        foreach (int slot in _ships.Slots)
            if (_ships.MotionOf(slot) is { } motion && Find(slot, _ships.Around(slot), motion) is { } scrape) _scrapes.Add(scrape);
        foreach (var scrape in _scrapes)
        {
            var ev = scrape;
            if (_spaces.EntityOf(scrape.Slot) is var ship && ship != Entity.Null) EventBus.Raise(ship, ref ev);
        }
        _scrapes.Clear();
    }

    private ShipScrapeEvent? Find(int slot, int around, in ShipMotion motion)
    {
        var rules = _impacts.Rules;
        if (motion.Velocity.Length < rules.ScrapeMinSpeed && motion.Turning == Vector3.Zero) return null;
        if (_ships.HullOf(slot) is not { } hull || Core.WorldQuery is not ShipWorldQuery world) return null;

        // Even the fastest corner cannot scrape below this speed.
        if (motion.Velocity.Length + motion.Turning.Length() * (hull.Center.Length() + hull.Half.Length()) < rules.ScrapeMinSpeed) return null;
        var pose = new SpacePose(_spaces.Map.Middle(around) + motion.Position, motion.Rotation);
        float reach = _ships.Rules.Clearance + rules.ScrapeReach, fastest = rules.ScrapeMinSpeed;
        Vector3 along = default;
        Vector3D<double> sum = default;
        Entity surface = Entity.Null;
        int touches = 0;
        for (int side = 0; side < 6; side++)
        {
            Vector3 face = default;
            face[side / 2] = side % 2 == 0 ? 1f : -1f;
            Vector3 way = Vector3.Transform(face, pose.TurnFloat);
            foreach (var point in hull.Facing(face, _ships.Rules.LookPoints))
            {
                var from = pose.Of(point.ToDouble());
                Vector3 moves = motion.VelocityAt(point.ToDouble()).ToFloat();
                if (moves.LengthSquared() < rules.ScrapeMinSpeed * rules.ScrapeMinSpeed) continue;
                if (!world.RaycastFor(slot, from, way, reach, out var hit)) continue;
                moves -= hit.Normal * Vector3.Dot(moves, hit.Normal);
                if (moves.Length() < rules.ScrapeMinSpeed) continue;
                sum += from + (way * hit.Distance).ToDouble() - pose.Offset;
                touches++;
                if (moves.Length() is var speed && speed >= fastest) (fastest, along, surface) = (speed, moves, hit.Surface);
            }
        }
        return touches > 0 ? new ShipScrapeEvent(slot, around, pose.Offset + sum / touches, along, surface) : null;
    }
}
