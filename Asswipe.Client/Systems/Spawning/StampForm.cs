using System.Globalization;
using System.Numerics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Space;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>Where a stamp goes when it isn't counted from a body.</summary>
public enum StampSpot : byte { Mouse, Ahead }

/// <summary>What the Levels tab of the spawn menu is filled in with.</summary>
public sealed class StampForm
{
    public LevelStampComponent What = new() { Level = string.Empty, On = string.Empty };
    public StampSpot Spot;
    /// <summary>How far (m) in front of the view it goes.</summary>
    public float Distance = 50f;
    public readonly List<PropertyTable.Row> Rows = new();

    /// <summary>Takes its numbers from a stamp that is to be moved.</summary>
    public void Take(in LevelStampComponent from) => What = from;

    /// <summary>Lists what can be filled in: which rows there are depends on where it goes.</summary>
    public void Build(IReadOnlyList<string> bodies)
    {
        Rows.Clear();
        if (What.On.Length > 0 && !bodies.Contains(What.On)) What.On = string.Empty;
        const string click = "Where I click", ahead = "In front of me", on = "On ";
        Rows.Add(PropertyTable.Row.Of("Where", () => What.On.Length > 0 ? on + What.On : Spot == StampSpot.Mouse ? click : ahead,
            () => new[] { click, ahead }.Concat(bodies.Select(b => on + b)).ToList(), where =>
            {
                What.On = where is click or ahead ? string.Empty : where[on.Length..];
                if (What.On.Length == 0) Spot = where == click ? StampSpot.Mouse : StampSpot.Ahead;
            }));
        if (What.On.Length > 0)
        {
            Number("Latitude", () => What.Latitude, v => What.Latitude = Math.Clamp(v, -90.0, 90.0), "0.####");
            Number("Longitude", () => What.Longitude, v => What.Longitude = Math.IEEERemainder(v, 360.0), "0.####");
        }
        else if (Spot == StampSpot.Ahead) Number("Distance", () => Distance, v => Distance = MathF.Max(0f, (float)v));
        Number("Height", () => What.Height, v => What.Height = v);
        Number("Heading", () => What.Heading, v => What.Heading = Around(v));
        Number("Tilt up", () => What.Pitch, v => What.Pitch = Around(v));
        Number("Tilt over", () => What.Roll, v => What.Roll = Around(v));
        Number("Speed east", () => What.Velocity.X, v => What.Velocity.X = (float)v);
        Number("Speed up", () => What.Velocity.Y, v => What.Velocity.Y = (float)v);
        Number("Speed north", () => What.Velocity.Z, v => What.Velocity.Z = (float)v);
    }

    private void Number(string name, Func<double> get, Action<double> set, string format = "0.##") =>
        Rows.Add(new(name, () => get().ToString(format, CultureInfo.InvariantCulture), v => set(v)));

    private static float Around(double degrees) => (float)Math.IEEERemainder(degrees, 360.0);

    /// <summary>A length as people say it.</summary>
    public static string Metres(double m) => double.IsInfinity(m) ? "never comes back"
        : Math.Abs(m) >= 1000.0 ? (m / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " km" : m.ToString("0", CultureInfo.InvariantCulture) + " m";
}
