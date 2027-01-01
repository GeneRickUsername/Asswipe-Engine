using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Moves and turns a settlement as one piece. Its roads are kept as latitudes and longitudes, so on a planet every node goes along
/// with one turn of the whole ball: nothing in the town is stretched, wherever it goes. Without a planet it slides over the floor.
/// </summary>
public static class SettlementPlacement
{
    /// <summary>Digits a latitude or longitude is kept with: about a centimetre on a planet the size of the Earth.</summary>
    private const int Digits = 7;

    public static bool OnPlanet(in SettlementComponent town) => !string.IsNullOrWhiteSpace(town.On);

    /// <summary>The direction of a latitude and longitude from the middle of the planet.</summary>
    public static Vector3D<double> Direction(double latitude, double longitude) =>
        Vector3D.Transform(Vector3D<double>.UnitY, SolarSystem.Level(latitude, longitude));

    /// <summary>The middle of a town on a planet, as a direction. False when it has no roads yet.</summary>
    public static bool TryMiddle(in SettlementComponent town, out Vector3D<double> way)
    {
        way = default;
        if (!OnPlanet(town) || town.Nodes is not { Count: > 0 }) return false;
        foreach (var node in town.Nodes) way += Direction(node.Latitude, node.Longitude);
        if (way.LengthSquared < 1e-12) return false;
        way = Vector3D.Normalize(way);
        return true;
    }

    /// <summary>The middle of a town on a flat map.</summary>
    public static (double X, double Z) FlatMiddle(in SettlementComponent town) =>
        town.Nodes is { Count: > 0 } nodes ? (nodes.Average(n => (double)n.X), nodes.Average(n => (double)n.Z)) : (0.0, 0.0);

    /// <summary>Puts the middle of a town at a direction from the middle of its planet. What faced north still does.</summary>
    public static bool MoveTo(ref SettlementComponent town, in Vector3D<double> way)
    {
        if (!TryMiddle(town, out var middle)) return false;
        var (fromLatitude, fromLongitude) = SolarSystem.Coordinates(middle);
        var (latitude, longitude) = SolarSystem.Coordinates(Vector3D.Normalize(way));
        Carry(ref town, SolarSystem.Level(latitude, longitude) * Quaternion<double>.Conjugate(SolarSystem.Level(fromLatitude, fromLongitude)));
        return true;
    }

    /// <summary>Puts the middle of a town at a place of a flat map.</summary>
    public static void MoveTo(ref SettlementComponent town, double x, double z)
    {
        var (fromX, fromZ) = FlatMiddle(town);
        Flat(ref town, node => (node.X + x - fromX, node.Z + z - fromZ));
    }

    /// <summary>Turns a town round its middle, counter-clockwise seen from above (degrees).</summary>
    public static void Turn(ref SettlementComponent town, double degrees)
    {
        double angle = degrees * Math.PI / 180.0;
        if (TryMiddle(town, out var middle))
        {
            Carry(ref town, Quaternion<double>.CreateFromAxisAngle(middle, angle));
            return;
        }
        var (x, z) = FlatMiddle(town);
        var (sin, cos) = Math.SinCos(angle);
        Flat(ref town, node => (x + (node.X - x) * cos + (node.Z - z) * sin, z - (node.X - x) * sin + (node.Z - z) * cos));
    }

    /// <summary>Puts one point of the roads somewhere else: at a direction on a planet, at X and Z on a flat map.</summary>
    public static void MoveNode(ref SettlementComponent town, int id, in Vector3D<double> to)
    {
        if (town.Nodes == null) return;
        bool planet = OnPlanet(town);
        var (latitude, longitude) = planet ? SolarSystem.Coordinates(Vector3D.Normalize(to)) : default;
        var (x, z) = (to.X, to.Z);
        town.Nodes = town.Nodes.Select(node => node.Id != id ? node : new SettlementNode
        {
            Id = id,
            Latitude = planet ? Math.Round(latitude, Digits) : node.Latitude,
            Longitude = planet ? Math.Round(longitude, Digits) : node.Longitude,
            X = planet ? node.X : (float)Math.Round(x, 2),
            Z = planet ? node.Z : (float)Math.Round(z, 2)
        }).ToList();
    }

    private static void Carry(ref SettlementComponent town, Quaternion<double> turn) =>
        town.Nodes = town.Nodes.Select(node =>
        {
            var (latitude, longitude) = SolarSystem.Coordinates(Vector3D.Normalize(Vector3D.Transform(Direction(node.Latitude, node.Longitude), turn)));
            return new SettlementNode { Id = node.Id, Latitude = Math.Round(latitude, Digits), Longitude = Math.Round(longitude, Digits), X = node.X, Z = node.Z };
        }).ToList();

    private static void Flat(ref SettlementComponent town, Func<SettlementNode, (double X, double Z)> to)
    {
        if (town.Nodes == null) return;
        town.Nodes = town.Nodes.Select(node =>
        {
            var (x, z) = to(node);
            return new SettlementNode { Id = node.Id, Latitude = node.Latitude, Longitude = node.Longitude, X = (float)Math.Round(x, 2), Z = (float)Math.Round(z, 2) };
        }).ToList();
    }
}
