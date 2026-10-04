namespace Asswipe.Engine.Extensions;

public static class QuadtreeLODMath
{
    /// <summary>
    /// Calculates the minimum quadtree LOD level needed to achieve a target chunk size (or smaller).
    /// </summary>
    /// <param name="planetRadius">The radius of the planet in meters.</param>
    /// <param name="targetChunkSize">The desired chunk edge length in meters (e.g. 1024.0).</param>
    /// <returns>The minimum LOD level required (rounded up).</returns>
    public static int CalculateRequiredLODLevel(double planetRadius, double targetChunkSize)
    {
        if (targetChunkSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetChunkSize), "Target size must be positive.");

        // Root quadtree face size (Level 0) for a normalized cube-to-sphere face is 2 * radius
        double rootFaceSize = planetRadius * 2.0;

        if (targetChunkSize >= rootFaceSize)
            return 0;

        // Level = log2(RootFaceSize / TargetChunkSize)
        double exactLevel = Math.Log2(rootFaceSize / targetChunkSize);

        // Ceiling ensures the resulting chunk size is <= targetChunkSize
        return (int)Math.Ceiling(exactLevel);
    }

    /// <summary>
    /// Returns the actual chunk size in meters for a given planet radius and LOD level.
    /// </summary>
    public static double GetChunkSizeAtLevel(double planetRadius, int lodLevel)
    {
        double rootFaceSize = planetRadius * 2.0;
        return rootFaceSize / Math.Pow(2.0, lodLevel);
    }
}