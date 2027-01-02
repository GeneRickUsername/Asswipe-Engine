using System.Globalization;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Edits the state at map start in the system axes, relative to the body's parent.</summary>
internal sealed class MapOrbitProperties(SolarSystem system, SkyPlaceComponent sky, MapEntity settings, int index, SolarBodySystem? bodies = null, GroundSystem? ground = null)
{
    private readonly double _epoch = sky.Hours * 3600;
    private readonly List<SkyOrbit> _states = [.. sky.Orbits ?? []];

    public IEnumerable<PropertyTable.Row> Rows()
    {
        var body = system.Bodies[index];
        int parent = system.Around(index);
        yield return new("Relative to", () => parent < 0 ? "System origin" : system.Bodies[parent].Id);
        yield return new("Radius (km)", () => Format(body.Radius));
        if (body.Star)
        {
            double tK = ClimateInputs.InferStarTemperatureK(body);
            yield return new("Star Temp", () => $"{tK:0} K");
        }
        else if (bodies != null && ground != null)
        {
            var planetEnt = bodies.PlanetOf(body.Id);
            var loadedGround = planetEnt != Entity.Null ? ground.Soon(planetEnt.Get<PlanetComponent>()) : null;
            if (loadedGround != null)
            {
                var cl = loadedGround.Climate;
                yield return new("Insolation", () => $"{cl.MeanInsolationWm2:0} W/m2");
                yield return new("Climate Temp", () => $"{cl.MeanTemperatureC:0.#} C ({cl.MinTemperatureC:0}..{cl.MaxTemperatureC:0})");
                yield return new("Mean Rain", () => cl.Inputs.HasAtmosphere ? $"{cl.MeanRain * 100f:0}%" : "Airless (0%)");
                yield return new("Water Cover", () => cl.HasWater ? $"{cl.OceanCoverageFraction * 100f:0.#}% ({loadedGround.SeaLevelMeters:0.#} m)" : "0% (Dry)");
                yield return new("Circulation", () => cl.TidallyLockedToStar ? "Eyeball (locked)" : cl.CirculationCells > 0 ? $"{cl.CirculationCells}-cell" : "None");
                if (cl.DrySubSeaBasinCount > 0 || cl.ElevatedLakeBasinCount > 0)
                    yield return new("Hydrology", () => $"{cl.DrySubSeaBasinCount} dry low, {cl.ElevatedLakeBasinCount} high lake");
            }
        }
        foreach (bool speed in new[] { false, true })
        foreach (int axis in new[] { 0, 1, 2 })
        {
            string label = (speed ? "Vel " : "Pos ") + "XYZ"[axis] + (speed ? " (m/s)" : " (km)");
            double Read()
            {
                var state = State(index);
                var v = speed ? state.Velocity : state.Position / 1000.0;
                return axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
            }
            bool Set(double value)
            {
                if (!double.IsFinite(value) || Math.Abs(value) > (speed ? 1e9 : 1e13)) return false;
                var state = State(index);
                var v = speed ? state.Velocity : state.Position;
                double component = speed ? value : value * 1000;
                if (axis == 0) v.X = component;
                else if (axis == 1) v.Y = component;
                else v.Z = component;
                var next = new SkyOrbit { Body = body.Id, Epoch = _epoch,
                    Position = speed ? state.Position : v, Velocity = speed ? v : state.Velocity };
                if (parent >= 0 && next.Position.Length < 1) return false;
                // Moving the central star alone should not translate its entire system with it.
                var edits = new List<SkyOrbit> { next };
                if (parent < 0)
                    for (int child = 0; child < system.Bodies.Count; child++)
                    {
                        if (system.Around(child) != index) continue;
                        var at = State(child);
                        at.Position += state.Position - next.Position;
                        at.Velocity += state.Velocity - next.Velocity;
                        if (at.Position.Length < 1) return false;
                        edits.Add(at);
                    }
                foreach (var edit in edits)
                {
                    _states.RemoveAll(s => s.Body == edit.Body);
                    _states.Add(edit);
                }
                settings.SetOverride("SkyPlace", "orbits", _states.Select(Encode).ToList());
                return true;
            }
            yield return new(label, () => Format(Read()),
                SetText: text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && Set(v));
        }
    }

    private SkyOrbit State(int i)
    {
        string id = system.Bodies[i].Id;
        var entry = _states.FirstOrDefault(s => s.Body == id);
        var orbit = system.OrbitOf(i);
        if (entry != null) orbit = new Orbit(entry.Position, entry.Velocity, orbit.Mu, entry.Epoch);
        var (p, v) = orbit.At(_epoch);
        return new SkyOrbit { Body = id, Epoch = _epoch, Position = p, Velocity = v };
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static object Vector(Vector3D<double> v) => new List<object> { Format(v.X), Format(v.Y), Format(v.Z) };
    private static object Encode(SkyOrbit state) => new Dictionary<string, object>
    {
        ["body"] = state.Body, ["epoch"] = Format(state.Epoch),
        ["position"] = Vector(state.Position), ["velocity"] = Vector(state.Velocity)
    };
}
