using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Puts moons and satellites where their formula says they are. Client and server do the same from the same clock. Runs right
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
    public ShipMotion? MotionOf(in RailsComponent rails, int around, Vector3 spin)
    {
        if (!_bodies.TrySky(out var system, out double time, out double speed)) return null;
        if (!_bodies.TryPlanet(around, out string home, out var frame)) return null;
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
        if (!_bodies.TrySky(out var system, out double time, out _) || !_bodies.TryPlanet(around, out string home, out var frame)) return chart;
        int from = system.IndexOf(home);
        if (from < 0) return chart;
        var toPlanet = Quaternion<double>.Conjugate(system.Turned(from, time));
        for (int i = 0; i < system.Bodies.Count; i++)
        {
            var path = new List<Vector3D<double>>();
            if (system.Around(i) is >= 0 and var middle && double.IsFinite(system.OrbitOf(i).Period))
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
