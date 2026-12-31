using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Puts moons, satellites and ships that coast where their formula says they are. Client and server do the same from the same clock. Runs right
/// before <see cref="ShipSystem"/>, which carries people and views between the spaces.
/// </summary>
public sealed class RailsSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private SolarBodySystem _bodies = default!;

    /// <summary>Speeds are measured over this many seconds.</summary>
    private const double Step = 0.01;

    private static readonly QueryDescription Railed = new QueryDescription().WithAll<RailsComponent, ShipComponent, SpaceComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -196;

    public override void Update(float deltaTime) => Look();

    public void Look()
    {
        double now = Core.NetworkMessageManager.Clock.Now.TotalSeconds;
        Core.World.Query(in Railed, (Entity e, ref RailsComponent rails, ref ShipComponent ship) =>
        {
            if (rails.Left || MotionOf(rails, ship.Around, SpinOf(e)) is not { } motion) return;
            ship.Motion = motion;
            ship.Since = now;
        });
    }

    public static Vector3 SpinOf(Entity e) => e.Has<SpinComponent>() ? e.Get<SpinComponent>().TurnsPerMinute * TurningFrame.TurnPerMinute : Vector3.Zero;

    /// <summary>Where something on rails is in the space around it, from the middle of that. Null when that space has no planet to count from.</summary>
    /// <param name="real">As fast as it really goes, however fast the time in the sky does.</param>
    public ShipMotion? MotionOf(in RailsComponent rails, int around, Vector3 spin, bool real = false)
    {
        if (!_bodies.TrySky(out var system, out double time, out double speed)) return null;
        if (!_bodies.TryPlanet(around, out string home, out var frame)) return null;
        if (real) speed = 1.0;
        int from = system.IndexOf(home), to = system.IndexOf(rails.Body);
        if (from < 0 || to < 0) return null;
        var middle = _spaces.Map.Middle(around);
        var was = At(system, rails, from, to, frame, time, spin);
        var next = At(system, rails, from, to, frame, time + Step * speed, spin);
        var turned = Quaternion<double>.Conjugate(was.Turn) * next.Turn;
        double side = turned.W < 0.0 ? -2.0 / Step : 2.0 / Step;
        // Who is aboard a satellite floats, unless it spins: that the planet under it turns isn't felt.
        Vector3 turning = rails.Orbits ? spin : new Vector3D<double>(turned.X * side, turned.Y * side, turned.Z * side).ToFloat();
        return new ShipMotion(was.Offset - middle, was.Turn, (next.Offset - was.Offset) / Step, turning, Vector3.Zero);
    }

    /// <summary>
    /// The orbit something is on that moves like this, round the body that pulls it the most: where it is and how fast it goes, in
    /// axes that don't turn with the ground. Engines make it another one. False when the space has no planet with a place in the sky.
    /// </summary>
    /// <param name="held">The body it went round until now, which keeps it a little longer.</param>
    public bool TryRow(int around, in ShipMotion motion, out RailsComponent rails, string held = "")
    {
        rails = default;
        if (!TryGround(around, out var system, out int home, out var frame, out double time, out var toSystem, out var spin)) return false;
        var from = _spaces.Map.Middle(around) + motion.Position - frame.Middle;
        var place = Vector3D.Transform(from, toSystem);
        var velocity = Vector3D.Transform(motion.Velocity + Vector3D.Cross(spin, from), toSystem);
        int body = system.Pulls(system.At(home, time).Position + place, time, system.IndexOf(held));
        if (body != home)
        {
            place -= system.Between(home, body, time);
            velocity -= system.At(body, time).Velocity - system.At(home, time).Velocity;
        }
        rails = new RailsComponent
        {
            Body = system.Bodies[body].Id, Mu = system.Bodies[body].Mu * 1e9, Since = time, Turn = Quaternion<double>.Normalize(toSystem * motion.Rotation),
            Position = place, Velocity = velocity
        };
        return place.Length > 1.0 && rails.Mu > 0.0;
    }

    /// <summary>
    /// How a ship moves some seconds later. Its engines, and every body but the one that pulls it the most, change the orbit it is
    /// on, half before and half after it goes along it.
    /// </summary>
    public ShipMotion Fly(int around, in ShipMotion motion, double seconds)
    {
        var turned = motion.After(seconds);
        var push = Vector3D.Transform(motion.Push.ToDouble(), motion.Rotation) * (seconds * 0.5);
        if (motion.Held != Vector3.Zero || !TryRow(around, motion with { Velocity = motion.Velocity + push }, out var row) || !_bodies.TrySky(out var system, out _, out _)) return turned;
        int body = system.IndexOf(row.Body);
        double then = row.Since + seconds;
        row.Velocity += system.Others(body, row.Since).At(row.Position) * (seconds * 0.5);
        var (position, velocity) = row.Orbit.At(then);
        velocity += system.Others(body, then).At(position) * (seconds * 0.5);
        if (Here(around, system, body, position, velocity, then) is not { } here) return turned;
        push = Vector3D.Transform(motion.Push.ToDouble(), turned.Rotation) * (seconds * 0.5);
        return turned with { Position = here.Position, Velocity = here.Velocity + push };
    }

    /// <summary>The same motion, counted from another space. Null when no planet with a place in the sky lies in one of them.</summary>
    public ShipMotion? Carry(in ShipMotion motion, int from, int to)
    {
        if (!TryRow(from, motion, out var row) || !_bodies.TrySky(out var system, out _, out _) || Here(to, system, system.IndexOf(row.Body), row.Position, row.Velocity, row.Since) is not { } here) return null;
        var rotation = Quaternion<double>.Normalize(here.Turn * row.Turn);
        var fall = Vector3D.Transform(motion.Fall.ToDouble(), Quaternion<double>.Normalize(rotation * Quaternion<double>.Conjugate(motion.Rotation)));
        return motion with { Position = here.Position, Velocity = here.Velocity, Rotation = rotation, Fall = fall.ToFloat() };
    }

    /// <summary>From a body, in the system's axes, to a space: place, speed, and the turn between the axes.</summary>
    private (Vector3D<double> Position, Vector3D<double> Velocity, Quaternion<double> Turn)? Here(int around, SolarSystem system, int body, Vector3D<double> place, Vector3D<double> velocity, double time)
    {
        if (!TryGround(around, out _, out int home, out var frame, out _, out _, out var spin)) return null;
        if (body != home)
        {
            place += system.Between(home, body, time);
            velocity += system.At(body, time).Velocity - system.At(home, time).Velocity;
        }
        var back = Quaternion<double>.Normalize(frame.Turn * Quaternion<double>.Conjugate(system.Turned(home, time)));
        var from = Vector3D.Transform(place, back);
        return (frame.Middle + from - _spaces.Map.Middle(around), Vector3D.Transform(velocity, back) - Vector3D.Cross(spin, from), back);
    }

    /// <summary>How much all the other bodies pull something on an orbit, as a share of the pull of the one it goes round.</summary>
    public double OthersShare(in RailsComponent rails)
    {
        if (!rails.Orbits || !_bodies.TrySky(out var system, out double time, out _) || system.IndexOf(rails.Body) is var body && body < 0) return 0.0;
        var at = rails.Orbit.At(time).Position;
        return system.Others(body, time).At(at).Length / Math.Max(system.Pull(body, at).Length, 1e-12);
    }

    /// <summary>What moves things over the planet of a space, beside its pull. Null when it has none with a place in the sky.</summary>
    public GravitySky? SkyOver(int slot)
    {
        if (!TryGround(slot, out var system, out int home, out var frame, out double time, out var toSystem, out var spin)) return null;
        var planet = _bodies.PlanetOf(system.Bodies[home].Id).Get<PlanetComponent>();
        return new GravitySky(slot, frame.Middle, planet.Radius + planet.MaxElevationInMeters, toSystem, spin, system.Others(home, time));
    }

    /// <summary>How fast the planet of a space would carry something along that turned with it (m/s).</summary>
    public Vector3D<double> TurnsAlong(int around, in Vector3D<double> position) =>
        TryGround(around, out _, out _, out var frame, out _, out _, out var spin) ? Vector3D.Cross(spin, _spaces.Map.Middle(around) + position - frame.Middle) : default;

    /// <summary>The planet that lies in a space, how to get from the axes there to those of its solar system, and how fast it turns (radians a second, in the axes there).</summary>
    private bool TryGround(int slot, out SolarSystem system, out int body, out PlanetFrame frame, out double time, out Quaternion<double> toSystem, out Vector3D<double> spin)
    {
        (body, frame, toSystem, spin) = (-1, default, Quaternion<double>.Identity, default);
        if (!_bodies.TrySky(out system, out time, out _) || !_bodies.TryPlanet(slot, out string home, out frame) || (body = system.IndexOf(home)) < 0) return false;
        var now = system.Turned(body, time);
        toSystem = Quaternion<double>.Normalize(now * Quaternion<double>.Conjugate(frame.Turn));
        // Over a whole second, so that late times leave enough digits.
        var turned = Quaternion<double>.Conjugate(now) * system.Turned(body, time + 1.0);
        double side = turned.W < 0.0 ? -2.0 : 2.0;
        spin = Vector3D.Transform(new Vector3D<double>(turned.X * side, turned.Y * side, turned.Z * side), frame.Turn);
        return true;
    }

    /// <summary>The seconds of a path that never comes back that are worth drawing.</summary>
    private const double OpenPath = 3600.0;

    /// <summary>The path something on rails goes round its body, as it lies in the space around it now.</summary>
    public void Trace(in RailsComponent rails, int around, int points, List<Vector3D<double>> path)
    {
        path.Clear();
        if (!rails.Orbits || !_bodies.TrySky(out var system, out double time, out _) || !_bodies.TryPlanet(around, out string home, out var frame)) return;
        int from = system.IndexOf(home), to = system.IndexOf(rails.Body);
        if (from < 0 || to < 0) return;
        var toPlanet = Quaternion<double>.Conjugate(system.Turned(from, time));
        var middle = system.Between(from, to, time);
        var orbit = rails.Orbit;
        double period = double.IsFinite(orbit.Period) ? orbit.Period : OpenPath;
        for (int i = 0; i <= points; i++) path.Add(frame.Out(Vector3D.Transform(middle + orbit.At(rails.Since + period * i / points).Position, toPlanet)));
    }

    /// <summary>Every body of the map's solar system, from the space around a planet, with the way each goes.</summary>
    public List<(SkyBody Body, Vector3D<double> At, List<Vector3D<double>> Path)> Chart(int around, int points)
    {
        var chart = new List<(SkyBody, Vector3D<double>, List<Vector3D<double>>)>();
        if (!_bodies.TrySky(out var system, out double time, out _) || !_bodies.TryChartFrame(around, system, out int from, out var frame)) return chart;
        var toPlanet = Quaternion<double>.Conjugate(system.Turned(from, time));
        for (int i = 0; i < system.Bodies.Count; i++)
        {
            var path = new List<Vector3D<double>>();
            if (points > 0 && system.Around(i) is >= 0 and var middle && double.IsFinite(system.OrbitOf(i).Period))
                for (int k = 0; k <= points; k++)
                    path.Add(frame.Out(Vector3D.Transform(system.Between(from, middle, time) + system.OrbitOf(i).At(time + system.OrbitOf(i).Period * k / points).Position, toPlanet)));
            chart.Add((system.Bodies[i], frame.Out(Vector3D.Transform(system.Between(from, i, time), toPlanet)), path));
        }
        return chart;
    }

    private static SpacePose At(SolarSystem system, in RailsComponent rails, int from, int to, in PlanetFrame frame, double time, Vector3 spin)
    {
        // Into the axes of the planet, which turn with it, and from there to where it lies.
        var toPlanet = Quaternion<double>.Conjugate(system.Turned(from, time));
        var place = system.Between(from, to, time);
        var turn = system.Turned(to, time);
        if (rails.Orbits)
        {
            place += rails.Orbit.At(time).Position;
            turn = rails.Turn;
            double rate = spin.Length();
            if (rate > 1e-9) turn *= Quaternion<double>.CreateFromAxisAngle(spin.ToDouble() / rate, Math.IEEERemainder(rate * (time - rails.Since), Math.Tau));
        }
        return new SpacePose(frame.Out(Vector3D.Transform(place, toPlanet)), Quaternion<double>.Normalize(frame.Turn * toPlanet * turn));
    }
}
