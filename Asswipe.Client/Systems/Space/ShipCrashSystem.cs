using System.Numerics;
using Asswipe.Client.Systems.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Space;

/// <summary>
/// Finds ships that run into something: one that all at once goes slower, with something solid right there. That is all a client
/// needs to know, whether it flies the ship itself or only hears of it. Raises <see cref="ShipCrashEvent"/> on the ship.
///
/// PostPhysics / 48: the ships have moved, and the sounds come after.
/// </summary>
public sealed class ShipCrashSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 48;

    private readonly record struct Follow(int Around, ShipMotion Motion, float Cooldown);

    private readonly Dictionary<int, Follow> _followed = [];
    private readonly List<(int Slot, ShipCrashEvent Crash)> _crashes = [];

    public override void Update(float deltaTime)
    {
        foreach (int slot in _ships.Slots)
        {
            if (_ships.MotionOf(slot) is not { } now) continue;
            int around = _ships.Around(slot);
            float cooldown = 0f;
            if (_followed.TryGetValue(slot, out var last) && last.Around == around)
            {
                cooldown = MathF.Max(0f, last.Cooldown - deltaTime);
                if (cooldown <= 0f && Find(slot, around, last.Motion, now) is { } crash)
                {
                    cooldown = _impacts.Rules.ShipCooldown;
                    _crashes.Add((slot, crash));
                }
            }
            _followed[slot] = new Follow(around, now, cooldown);
        }
        foreach (var (slot, crash) in _crashes)
        {
            var ev = crash;
            if (_spaces.EntityOf(slot) is var ship && ship != Entity.Null) EventBus.Raise(ship, ref ev);
        }
        _crashes.Clear();
    }

    /// <summary>The hardest hit of any point of the hull. Null when nothing solid stopped it.</summary>
    private ShipCrashEvent? Find(int slot, int around, in ShipMotion before, in ShipMotion now)
    {
        var rules = _impacts.Rules;
        if (_ships.HullOf(slot) is not { } hull || Core.WorldQuery is not ShipWorldQuery world) return null;
        double turned = (before.Turning - now.Turning).Length() * (hull.Center.Length() + hull.Half.Length());
        if ((before.Velocity - now.Velocity).Length + turned < rules.ShipMinSpeed) return null;

        var pose = new SpacePose(_spaces.Map.Middle(around) + now.Position, now.Rotation);
        ShipCrashEvent? hardest = null;
        int each = _ships.Rules.LookPoints;
        foreach (var point in hull.Facing(Vector3.One, each).Concat(hull.Facing(-Vector3.One, each)))
        {
            float speed = (float)ShipCrash.SpeedLost(before, now, point.ToDouble(), out var into);
            if (speed < rules.ShipMinSpeed || hardest is { } h && speed <= h.Speed) continue;
            var from = pose.Of(point.ToDouble());
            Vector3 way = into.ToFloat();
            if (!world.RaycastFor(slot, from, way, speed * rules.ShipLookSeconds + _ships.Rules.Clearance + rules.ShipLook, out var hit)) continue;
            hardest = new ShipCrashEvent(slot, around, from + (way * hit.Distance).ToDouble(), hit.Normal, speed, hit.Surface);
        }
        return hardest;
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => _followed.Clear();
}
