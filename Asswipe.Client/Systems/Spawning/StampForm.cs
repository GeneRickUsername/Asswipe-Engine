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
        int Places() => bodies.Count + 2;
        int Place() => What.On.Length > 0 ? 2 + bodies.ToList().IndexOf(What.On) : (int)Spot;
        Rows.Add(new("Where", () => Place() switch { 0 => "Where I click", 1 => "In front of me", _ => "On " + What.On }, step =>
        {
            int next = ((Place() + step) % Places() + Places()) % Places();
            What.On = next < 2 ? string.Empty : bodies[next - 2];
            if (next < 2) Spot = (StampSpot)next;
        }));
        if (What.On.Length > 0)
        {
            Number("Latitude", () => What.Latitude, v => What.Latitude = Math.Clamp(v, -90.0, 90.0), 0.1, "0.####");
            Number("Longitude", () => What.Longitude, v => What.Longitude = Math.IEEERemainder(v, 360.0), 0.1, "0.####");
        }
        else if (Spot == StampSpot.Ahead) Number("Distance", () => Distance, v => Distance = MathF.Max(0f, (float)v), 10.0);
        Number("Height", () => What.Height, v => What.Height = v, 1.0);
        Number("Heading", () => What.Heading, v => What.Heading = Around(v), 15.0);
        Number("Tilt up", () => What.Pitch, v => What.Pitch = Around(v), 5.0);
        Number("Tilt over", () => What.Roll, v => What.Roll = Around(v), 5.0);
        Number("Speed east", () => What.Velocity.X, v => What.Velocity.X = (float)v, 1.0);
        Number("Speed up", () => What.Velocity.Y, v => What.Velocity.Y = (float)v, 1.0);
        Number("Speed north", () => What.Velocity.Z, v => What.Velocity.Z = (float)v, 1.0);
    }

    private void Number(string name, Func<double> get, Action<double> set, double unit, string format = "0.##") =>
        Rows.Add(new(name, () => get().ToString(format, CultureInfo.InvariantCulture), step => set(get() + step * unit), v => set(v)));

    private static float Around(double degrees) => (float)Math.IEEERemainder(degrees, 360.0);

    /// <summary>A length as people say it.</summary>
    public static string Metres(double m) => double.IsInfinity(m) ? "never comes back"
        : Math.Abs(m) >= 1000.0 ? (m / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " km" : m.ToString("0", CultureInfo.InvariantCulture) + " m";
}
