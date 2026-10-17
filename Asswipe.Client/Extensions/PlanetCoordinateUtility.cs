using Asswipe.Shared.Components;
using Silk.NET.Maths;

namespace Asswipe.Client.Extensions;

public static class PlanetCoordinateUtility
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    /// <summary>
    /// Snaps a given raw Lat/Lon/Alt to the nearest grid segment origin 
    /// (every 1 degree lat, 1 degree lon, and 1000 meters altitude).
    /// </summary>
    public static SurfacePositionComponent GetClosestSegmentOrigin(double lat, double lon, double alt)
    {
        return new SurfacePositionComponent
        {
            Latitude = Math.Round(lat),
            Longitude = Math.Round(lon),
            Altitude = Math.Floor(alt / 1000.0) * 1000.0
        };
    }

    /// <summary>
    /// Converts Latitude, Longitude, and Altitude into a 3D Cartesian vector relative to the planet's center.
    /// (Assumes Y-up coordinate system).
    /// </summary>
    public static Vector3D<double> LatLonAltToPlanetCenter(double lat, double lon, double altitude, double planetRadius)
    {
        double latRad = lat * DegToRad;
        double lonRad = lon * DegToRad;
        double totalRadius = planetRadius + altitude;

        double x = totalRadius * Math.Cos(latRad) * Math.Cos(lonRad);
        double y = totalRadius * Math.Sin(latRad);
        double z = totalRadius * Math.Cos(latRad) * Math.Sin(lonRad);

        return new Vector3D<double>(x, y, z);
    }

    /// <summary>
    /// Converts a 3D Cartesian vector relative to the planet's center back into Latitude, Longitude, and Altitude.
    /// </summary>
    public static SurfacePositionComponent PlanetCenterToLatLonAlt(Vector3D<double> planetCenterPos, double planetRadius)
    {
        double r = planetCenterPos.Length;
        if (r == 0) return new SurfacePositionComponent { Latitude = 0, Longitude = 0, Altitude = -planetRadius };

        double lat = Math.Asin(planetCenterPos.Y / r) * RadToDeg;
        double lon = Math.Atan2(planetCenterPos.Z, planetCenterPos.X) * RadToDeg;
        double altitude = r - planetRadius;

        return new SurfacePositionComponent
        {
            Latitude = lat,
            Longitude = lon,
            Altitude = altitude
        };
    }

    /// <summary>
    /// Converts a SurfacePositionComponent into a local TransformComponent position (Cartesian) 
    /// relative to a given local grid origin segment.
    /// </summary>
    public static Vector3D<double> SurfaceToLocal(
        SurfacePositionComponent surfacePos,
        SurfacePositionComponent localOriginSegment,
        double planetRadius)
    {
        // 1. Get planet-center position of the target surface point
        Vector3D<double> targetPlanetCenter = LatLonAltToPlanetCenter(
            surfacePos.Latitude, surfacePos.Longitude, surfacePos.Altitude, planetRadius);

        // 2. Get planet-center position of the local grid origin
        Vector3D<double> originPlanetCenter = LatLonAltToPlanetCenter(
            localOriginSegment.Latitude, localOriginSegment.Longitude, localOriginSegment.Altitude, planetRadius);

        // 3. Local position is simply the difference vector
        return targetPlanetCenter - originPlanetCenter;
    }

    /// <summary>
    /// Converts a local TransformComponent position (Cartesian) back into a SurfacePositionComponent 
    /// using the active local grid origin segment.
    /// </summary>
    public static SurfacePositionComponent LocalToSurface(
        Vector3D<double> localPos,
        SurfacePositionComponent localOriginSegment,
        double planetRadius)
    {
        // 1. Get planet-center position of the local grid origin
        Vector3D<double> originPlanetCenter = LatLonAltToPlanetCenter(
            localOriginSegment.Latitude, localOriginSegment.Longitude, localOriginSegment.Altitude, planetRadius);

        // 2. Reconstruct target planet-center position
        Vector3D<double> targetPlanetCenter = originPlanetCenter + localPos;

        // 3. Convert back to Lat/Lon/Alt
        return PlanetCenterToLatLonAlt(targetPlanetCenter, planetRadius);
    }
}