using System.Numerics;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Ground;

/// <summary>
/// Bakes a compact 512x256 equirectangular global SPOM atlas (albedo+roughness RGBA8 and normalized height+water+slope RGBA16F)
/// directly from <see cref="PlanetGround"/> so distant planets and far planetary horizons render seamlessly via GPU
/// Silhouette Parallax Occlusion Mapping without meshing or uploading far terrain patches.
/// </summary>
public static class PlanetSpomBaker
{
    public const int Width = 2048;
    public const int Height = 1024;

    public readonly record struct SpomBiome(
        Vector3 ColorA,
        Vector3 ColorB,
        Vector3 ColorC,
        float Rain,
        float TempNorm,
        bool IsSnow,
        bool IsForest);

    public readonly record struct BakedAtlas(byte[] AlbedoRgba8, Half[] HeightRgba16F);

    private static readonly Vector3 RockColor = new(0.16f, 0.15f, 0.14f);
    private static readonly Vector3 RockColorB = new(0.24f, 0.21f, 0.17f);
    private static readonly Vector3 SnowColor = new(0.92f, 0.94f, 0.97f);
    private static readonly Vector3 DeepSea = new(0.015f, 0.055f, 0.175f);
    private static readonly Vector3 MidSea = new(0.032f, 0.145f, 0.320f);
    private static readonly Vector3 ShelfSea = new(0.085f, 0.385f, 0.465f);
    private static readonly Vector3 BeachSand = new(0.35f, 0.30f, 0.21f);

    public static BakedAtlas Bake(PlanetGround ground, float relief, IReadOnlyList<SpomBiome> biomes)
    {
        int count = Width * Height;
        var heights = new float[count];
        var effHeights = new float[count];
        var rains = new float[count];
        var warms = new float[count];

        double smallest = ground.Radius * Math.Tau / Width * 1.35;
        Parallel.For(0, Height, y =>
        {
            double lat = ((y + 0.5) / Height - 0.5) * Math.PI;
            double cosLat = Math.Cos(lat);
            double sinLat = Math.Sin(lat);
            int row = y * Width;
            for (int x = 0; x < Width; x++)
            {
                double lon = ((x + 0.5) / Width - 0.5) * Math.Tau;
                var dir = new Vector3D<double>(cosLat * Math.Cos(lon), sinLat, cosLat * Math.Sin(lon));
                var pt = ground.At(dir, smallest);
                int idx = row + x;
                heights[idx] = pt.Height;
                effHeights[idx] = ground.EffectiveHeightForTerrainShader(dir, pt.Height);
                rains[idx] = pt.Rain;
                warms[idx] = pt.Warmth;
            }
        });

        var albedo = new byte[count * 4];
        var heightHalf = new Half[count * 4];
        bool hasWater = ground.Climate.HasWater;
        float seaM = hasWater ? ground.SeaLevelMeters : (ground.Lowest - 100f);
        float reliefSafe = MathF.Max(relief, 1f);
        float seaRatio = ground.SeaLevelRatio;
        float lowM = ground.Lowest;
        float spanM = MathF.Max(ground.Highest - lowM, 1f);
        double dLon = Math.Tau / Width;
        double dLat = Math.PI / Height;
        double radius = Math.Max(ground.Radius, 10.0);

        Parallel.For(0, Height, y =>
        {
            double lat = ((y + 0.5) / Height - 0.5) * Math.PI;
            double cosLat = Math.Max(Math.Cos(lat), 0.08);
            int yMinus = Math.Max(0, y - 1);
            int yPlus = Math.Min(Height - 1, y + 1);
            double latDenom = Math.Max(1, yPlus - yMinus) * dLat * radius;
            double lonDenom = 2.0 * dLon * radius * cosLat;
            int row = y * Width;

            for (int x = 0; x < Width; x++)
            {
                int idx = row + x;
                int xMinus = (x + Width - 1) % Width;
                int xPlus = (x + 1) % Width;

                float hM = heights[idx];
                float effH = effHeights[idx];
                float hNorm = Math.Clamp((hM - lowM) / spanM, 0f, 1f);
                bool isWater = hasWater && effH < seaM;
                float signedAboveSeaNorm = hasWater ? Math.Clamp((effH - seaM) / spanM, -1f, 1f) : 1f;

                float slopeEast = Math.Clamp((float)((heights[row + xPlus] - heights[row + xMinus]) / lonDenom), -8f, 8f);
                float slopeNorth = Math.Clamp((float)((heights[yPlus * Width + x] - heights[yMinus * Width + x]) / latDenom), -8f, 8f);

                int hOut = idx * 4;
                heightHalf[hOut] = (Half)hNorm;
                heightHalf[hOut + 1] = (Half)signedAboveSeaNorm;
                heightHalf[hOut + 2] = (Half)slopeEast;
                heightHalf[hOut + 3] = (Half)slopeNorth;

                Vector3 col;
                float rough;
                if (isWater)
                {
                    float hRatio = effH / reliefSafe;
                    float shelf = Math.Clamp((hRatio - (seaRatio - 0.14f)) / 0.14f, 0f, 1f);
                    float depthT = SmoothStep(0f, 0.68f, Math.Clamp(hRatio / MathF.Max(seaRatio, 1e-5f), 0f, 1f));
                    col = Vector3.Lerp(DeepSea, MidSea, depthT);
                    col = Vector3.Lerp(col, ShelfSea, shelf * shelf * 0.82f);
                    rough = 0.14f;
                }
                else
                {
                    float rain = rains[idx];
                    float warmth = warms[idx];
                    float gradSq = slopeEast * slopeEast + slopeNorth * slopeNorth;
                    float slope = 1f - 1f / MathF.Sqrt(1f + gradSq);
                    float aboveSeaM = effH - seaM;

                    col = SampleBiomeColor(biomes, rain, warmth, out bool isSnowBiome);
                    rough = isSnowBiome ? 0.35f : 0.86f;

                    // Subtle beach fringe on gentle warm coastlines
                    if (hasWater && aboveSeaM >= -2f && aboveSeaM <= 4.5f)
                    {
                        float beachAlt = 1f - SmoothStep(2.0f, 4.2f, aboveSeaM);
                        float beachGentle = 1f - SmoothStep(0.032f, 0.088f, slope);
                        float beachWarm = SmoothStep(0.16f, 0.30f, warmth);
                        float beachMask = beachAlt * beachGentle * beachWarm;
                        if (beachMask > 0.01f) col = Vector3.Lerp(col, BeachSand, beachMask);
                    }

                    // Steep slopes expose weathered bedrock matching terrain.frag
                    float rockMask = SmoothStep(0.14f, 0.34f, slope);
                    if (rockMask > 0.01f)
                    {
                        Vector3 rock = Vector3.Lerp(RockColor, RockColorB, 0.35f);
                        col = Vector3.Lerp(col, rock, rockMask);
                    }

                    // Alpine snowline on high cold peaks matching terrain.frag
                    float hRatio = effH / reliefSafe;
                    float snowAlt = SmoothStep(0.68f, 0.86f, hRatio + (0.45f - warmth) * 0.35f);
                    float snowSlope = 1f - SmoothStep(0.24f, 0.48f, slope);
                    float snowMask = snowAlt * snowSlope;
                    if (snowMask > 0.01f && !isSnowBiome)
                    {
                        col = Vector3.Lerp(col, SnowColor, snowMask);
                        rough = Lerp(rough, 0.35f, snowMask);
                    }
                }

                int aOut = idx * 4;
                albedo[aOut] = ToByte(col.X);
                albedo[aOut + 1] = ToByte(col.Y);
                albedo[aOut + 2] = ToByte(col.Z);
                albedo[aOut + 3] = ToByte(rough);
            }
        });

        return new BakedAtlas(albedo, heightHalf);
    }

    private static Vector3 SampleBiomeColor(IReadOnlyList<SpomBiome> biomes, float rain, float warmth, out bool isSnow)
    {
        isSnow = false;
        if (biomes.Count == 0) return new Vector3(0.12f, 0.16f, 0.08f);

        int nearest = 0, second = 0;
        float nearestDist = float.MaxValue, secondDist = float.MaxValue;
        for (int i = 0; i < biomes.Count; i++)
        {
            float dr = rain - biomes[i].Rain;
            float dt = warmth - biomes[i].TempNorm;
            float d = MathF.Sqrt(dr * dr + dt * dt);
            if (d < nearestDist)
            {
                second = nearest;
                secondDist = nearestDist;
                nearest = i;
                nearestDist = d;
            }
            else if (d < secondDist)
            {
                second = i;
                secondDist = d;
            }
        }

        static Vector3 AvgColor(in SpomBiome b)
        {
            var baseCol = b.ColorA * 0.56f + b.ColorB * 0.28f + b.ColorC * 0.16f;
            if (b.IsForest) baseCol = Vector3.Lerp(baseCol, b.ColorA * 0.62f + b.ColorC * 0.22f, 0.36f);
            return baseCol;
        }

        var a = biomes[nearest];
        isSnow = a.IsSnow;
        var col = AvgColor(a);
        if (biomes.Count > 1)
        {
            float border = Math.Clamp(0.5f - (secondDist - nearestDist) / 0.085f, 0f, 1f);
            if (border > 0.01f)
                col = Vector3.Lerp(col, AvgColor(biomes[second]), border);
        }
        return col;
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / MathF.Max(e1 - e0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
}
