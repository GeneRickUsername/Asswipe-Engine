using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>
/// A cut-and-fill terrain grading pad on a spherical <see cref="PlanetGround"/>.
/// Inside the 2D oriented rectangle (<see cref="HalfX"/> × <see cref="HalfZ"/> with rounded corners), terrain is
/// graded onto the exact 3D plane passing through <see cref="Center"/> with normal <see cref="PlaneNormal"/> —
/// supporting both perfectly level building/stamp pads and smoothly sloped hillside road benches.
/// Outside the footprint, terrain blends back to natural elevation over <see cref="BlendMeters"/> using a C2 quintic
/// embankment curve (zero slope crease at either rim or toe).
/// </summary>
public readonly struct TerrainGradePad
{
    public const byte PriorityRoad = 0;
    public const byte PrioritySquare = 1;
    public const byte PriorityBuilding = 2;
    public const byte PriorityStamp = 3;

    /// <summary>Planet-local point on the target plane (distance from planet center = Radius + target height).</summary>
    public readonly Vector3D<double> Center;

    /// <summary>Unit radial direction of <see cref="Center"/> from the planet center (for fast dot-product culling).</summary>
    public readonly Vector3D<double> CenterDir;

    /// <summary>Outward unit normal of the target 3D plane in planet-local coordinates.</summary>
    public readonly Vector3D<double> PlaneNormal;

    /// <summary>Orthonormal plane-tangent axes in planet-local coordinates (both perpendicular to <see cref="PlaneNormal"/>).</summary>
    public readonly Vector3D<double> AxisX;
    public readonly Vector3D<double> AxisZ;

    /// <summary>Signed plane constant <c>Dot(Center, PlaneNormal)</c>.</summary>
    public readonly double PlaneD;

    /// <summary>Footprint half-extents (m) along <see cref="AxisX"/> and <see cref="AxisZ"/>.</summary>
    public readonly double HalfX;
    public readonly double HalfZ;

    /// <summary>Corner rounding radius (m) of the flat footprint.</summary>
    public readonly double CornerRadius;

    /// <summary>Width (m) of the outer C2 quintic cut/fill embankment skirt.</summary>
    public readonly double BlendMeters;

    /// <summary>Maximum distance from <see cref="Center"/> affected by this pad (m).</summary>
    public readonly double OuterRadius;

    /// <summary>Minimum cosine <c>Dot(dir, CenterDir)</c> that can possibly lie inside <see cref="OuterRadius"/>.</summary>
    public readonly double MinDot;

    /// <summary>Layer priority: higher tiers (Buildings/Stamps) grade cleanly on top of lower tiers (Roads/Squares).</summary>
    public readonly byte Priority;

    public TerrainGradePad(
        in Vector3D<double> center,
        in Vector3D<double> planeNormal,
        in Vector3D<double> axisX,
        in Vector3D<double> axisZ,
        double halfX,
        double halfZ,
        double blendMeters,
        double planetRadius,
        byte priority = PriorityBuilding,
        double cornerRadius = 0.75)
    {
        Center = center;
        double cLen = center.Length;
        CenterDir = cLen > 1e-6 ? center / cLen : Vector3D<double>.UnitY;

        var n = planeNormal.LengthSquared > 1e-12 ? Vector3D.Normalize(planeNormal) : CenterDir;
        if (Vector3D.Dot(n, CenterDir) < 0.0) n = -n;
        PlaneNormal = n;

        var ax = axisX - n * Vector3D.Dot(axisX, n);
        ax = ax.LengthSquared > 1e-12 ? Vector3D.Normalize(ax) : Vector3D.Normalize(Vector3D.Cross(Math.Abs(n.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX, n));
        var az = axisZ - n * Vector3D.Dot(axisZ, n);
        az = az.LengthSquared > 1e-12 ? Vector3D.Normalize(az) : Vector3D.Normalize(Vector3D.Cross(n, ax));
        // Re-orthogonalize az against ax while preserving handedness
        az = az - ax * Vector3D.Dot(az, ax);
        az = az.LengthSquared > 1e-12 ? Vector3D.Normalize(az) : Vector3D.Normalize(Vector3D.Cross(n, ax));

        AxisX = ax;
        AxisZ = az;
        PlaneD = Vector3D.Dot(center, n);
        HalfX = Math.Max(0.25, halfX);
        HalfZ = Math.Max(0.25, halfZ);
        CornerRadius = Math.Clamp(cornerRadius, 0.0, Math.Min(HalfX, HalfZ) * 0.85);
        BlendMeters = Math.Max(0.5, blendMeters);
        OuterRadius = Math.Sqrt(HalfX * HalfX + HalfZ * HalfZ) + BlendMeters;
        double ang = Math.Min(Math.PI * 0.5, (OuterRadius + 4.0) / Math.Max(planetRadius, 10.0));
        MinDot = Math.Cos(ang);
        Priority = priority;
    }

    /// <summary>Creates a level (planet-tangent) rectangular grading pad for a building, town square, or static LevelStamp.</summary>
    public static TerrainGradePad CreateLevel(
        in Vector3D<double> center,
        in Vector3D<double> axisX,
        in Vector3D<double> axisZ,
        double halfX,
        double halfZ,
        double blendMeters,
        double planetRadius,
        byte priority,
        double cornerRadius = 0.75)
    {
        var up = center.Length > 1e-6 ? Vector3D.Normalize(center) : Vector3D<double>.UnitY;
        return new TerrainGradePad(center, up, axisX, axisZ, halfX, halfZ, blendMeters, planetRadius, priority, cornerRadius);
    }

    /// <summary>
    /// Creates a cross-level, longitudinally sloped road-bench pad from <paramref name="pointA"/> to <paramref name="pointB"/>
    /// (both in planet-local space) so hillside roads cut cleanly into slopes without stair-stepping between segments.
    /// </summary>
    public static TerrainGradePad CreateRoadBench(
        in Vector3D<double> pointA,
        in Vector3D<double> pointB,
        double halfWidth,
        double blendMeters,
        double planetRadius,
        byte priority = PriorityRoad)
    {
        var center = (pointA + pointB) * 0.5;
        var up = center.Length > 1e-6 ? Vector3D.Normalize(center) : Vector3D<double>.UnitY;
        var seg = pointB - pointA;
        double len = seg.Length;
        if (len < 0.1)
        {
            var refAx = Math.Abs(up.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX;
            var rx = Vector3D.Normalize(Vector3D.Cross(refAx, up));
            return new TerrainGradePad(center, up, rx, Vector3D.Cross(up, rx), halfWidth, 0.5, blendMeters, planetRadius, priority, Math.Min(halfWidth * 0.5, 0.8));
        }

        var cross = Vector3D.Cross(up, seg);
        var axisX = cross.LengthSquared > 1e-12
            ? Vector3D.Normalize(cross)
            : Vector3D.Normalize(Vector3D.Cross(Math.Abs(up.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX, up));
        var planeNormal = Vector3D.Cross(seg, axisX);
        if (planeNormal.LengthSquared < 1e-12) planeNormal = up;
        else planeNormal = Vector3D.Normalize(planeNormal);
        if (Vector3D.Dot(planeNormal, up) < 0.0) planeNormal = -planeNormal;
        // Clamp extreme vertical cliff segments so planeNormal never tilts past ~40 degrees from planet up
        if (Vector3D.Dot(planeNormal, up) < 0.76) planeNormal = up;

        var axisZ = Vector3D.Normalize(Vector3D.Cross(axisX, planeNormal));
        return new TerrainGradePad(
            center, planeNormal, axisX, axisZ,
            halfWidth, len * 0.5 + 0.45, blendMeters, planetRadius,
            priority, cornerRadius: Math.Min(halfWidth * 0.45, 0.85));
    }

    /// <summary>
    /// Evaluates this pad along unit planet direction <paramref name="direction"/>.
    /// Returns false immediately if outside the bounding cone or outer embankment skirt.
    /// </summary>
    public bool TryEvaluate(in Vector3D<double> direction, double planetRadius, out double padHeight, out double weight)
    {
        padHeight = 0.0;
        weight = 0.0;
        if (Vector3D.Dot(direction, CenterDir) < MinDot) return false;

        double denom = Vector3D.Dot(direction, PlaneNormal);
        if (denom <= 0.25) return false;

        double r = PlaneD / denom;
        var p = direction * r;
        var rel = p - Center;
        double lx = Vector3D.Dot(rel, AxisX);
        double lz = Vector3D.Dot(rel, AxisZ);

        double innerX = HalfX - CornerRadius;
        double innerZ = HalfZ - CornerRadius;
        double qx = Math.Abs(lx) - innerX;
        double qz = Math.Abs(lz) - innerZ;
        double ox = qx > 0.0 ? qx : 0.0;
        double oz = qz > 0.0 ? qz : 0.0;
        double sd = Math.Sqrt(ox * ox + oz * oz) + Math.Min(Math.Max(qx, qz), 0.0) - CornerRadius;

        if (sd >= BlendMeters) return false;

        padHeight = r - planetRadius;
        if (sd <= 0.0)
        {
            weight = 1.0;
            return true;
        }

        double t = 1.0 - sd / BlendMeters;
        // C2 quintic smoothstep: zero 1st & 2nd derivative at rim (t=1) and outer toe (t=0)
        weight = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
        return true;
    }
}
