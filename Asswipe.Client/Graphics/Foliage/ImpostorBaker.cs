using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Graphics.Foliage;

/// <summary>
/// Automatically bakes 8×8 hemi-octahedral impostor atlases (Albedo+Alpha and ObjectNormal+Depth) directly from any
/// loaded <c>.glb</c> (starter templates or TreeGen Studio exports) and disk-caches them keyed by asset content hash.
/// Matches the exact hemi-octahedral parameterization decoded in <c>Assets/Shaders/impostor.frag</c>.
/// </summary>
public static class ImpostorBaker
{
    public const int GridSize = 8;
    public const int BakerVersion = 3;

    public sealed record CpuSubmeshInput(
        Vertex[] Vertices,
        uint[] Indices,
        CpuRgbaImage Albedo,
        Vector4 Tint,
        float AlphaCutoff,
        bool IsLeafCard,
        bool DoubleSided);

    public sealed record BakedImpostor(byte[] AlbedoAlpha, byte[] NormalDepth, int AtlasSize, int GridSize);

    private static readonly string CacheDir = ResolveCacheDir();

    private static string ResolveCacheDir()
    {
        string? env = Environment.GetEnvironmentVariable("ASSWIPE_IMPOSTOR_CACHE");
        if (string.IsNullOrWhiteSpace(env))
            env = Environment.GetEnvironmentVariable("ASSWIPE_SHADER_CACHE");
        string dir = !string.IsNullOrWhiteSpace(env)
            ? Path.Combine(env, "impostors")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsswipeEngine", "ImpostorCache");
        try { Directory.CreateDirectory(dir); } catch { /* best-effort */ }
        return dir;
    }

    /// <summary>
    /// Maps an 8×8 cell coordinate <c>(u, v) in [0..1]</c> to a unit upper-hemisphere view direction (Y >= 0).
    /// Exact inverse of <c>dirToHemiOct</c> in <c>impostor.frag</c>.
    /// </summary>
    public static Vector3 HemiOctToDir(float u, float v)
    {
        float x = u * 2f - 1f;
        float z = v * 2f - 1f;
        float rx = (x + z) * 0.5f;
        float rz = (x - z) * 0.5f;
        float ry = MathF.Max(0f, 1f - MathF.Abs(rx) - MathF.Abs(rz));
        return Vector3.Normalize(new Vector3(rx, ry, rz));
    }

    public static BakedImpostor GetOrBake(
        FoliageSpeciesPrototype species,
        string contentKey,
        IReadOnlyList<CpuSubmeshInput> submeshes,
        Vector3 boundsCenter,
        float boundsRadius)
    {
        int cellSize = Math.Clamp(species.ImpostorCellSize, 48, 256);
        int atlasSize = cellSize * GridSize;
        string cachePath = Path.Combine(CacheDir, $"{Sanitize(species.ID)}_v{BakerVersion}_{cellSize}_{contentKey}.imp");

        if (TryReadCache(cachePath, atlasSize, out var cached))
            return cached;

        var baked = Bake(submeshes, boundsCenter, MathF.Max(boundsRadius, 0.25f), cellSize);
        TryWriteCache(cachePath, baked);
        return baked;
    }

    /// <summary>Computes a fast stable hash of the model + external texture files so asset updates auto-rebake impostors.</summary>
    public static string ComputeContentKey(string modelPath, params string?[] texturePaths)
    {
        using var sha = SHA256.Create();
        void FeedFile(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) return;
            var fi = new FileInfo(p);
            byte[] meta = Encoding.UTF8.GetBytes($"{p.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks};");
            sha.TransformBlock(meta, 0, meta.Length, null, 0);
            if (fi.Length < 4 * 1024 * 1024)
            {
                byte[] bytes = File.ReadAllBytes(p);
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
        }

        FeedFile(modelPath);
        foreach (var tp in texturePaths) FeedFile(tp);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!)[..16].ToLowerInvariant();
    }

    private static BakedImpostor Bake(
        IReadOnlyList<CpuSubmeshInput> submeshes,
        Vector3 center,
        float radius,
        int cellSize)
    {
        int atlasSize = cellSize * GridSize;
        var albedoOut = new byte[atlasSize * atlasSize * 4];
        var normalOut = new byte[atlasSize * atlasSize * 4];

        // Parallel bake across all 64 hemi-octahedral viewing cells (takes ~120-250 ms across cores)
        Parallel.For(0, GridSize * GridSize, cellIdx =>
        {
            int gx = cellIdx % GridSize;
            int gy = cellIdx / GridSize;
            float u = GridSize > 1 ? gx / (float)(GridSize - 1) : 0.5f;
            float v = GridSize > 1 ? gy / (float)(GridSize - 1) : 0.5f;

            // Camera looks from center + dir * dist toward center (orthographic projection covering [-radius, +radius])
            Vector3 viewDir = HemiOctToDir(u, v);
            // Match impostor.frag basis exactly: right = normalize(cross(upRef, viewDir)), up = cross(viewDir, right)
            Vector3 upRef = MathF.Abs(viewDir.Y) > 0.985f ? new Vector3(0f, 0f, -1f) : Vector3.UnitY;
            Vector3 right = Vector3.Normalize(Vector3.Cross(upRef, viewDir));
            Vector3 up = Vector3.Cross(viewDir, right);

            int cellPxCount = cellSize * cellSize;
            var zBuf = new float[cellPxCount];
            var colR = new float[cellPxCount];
            var colG = new float[cellPxCount];
            var colB = new float[cellPxCount];
            var colA = new float[cellPxCount];
            var nrmX = new float[cellPxCount];
            var nrmY = new float[cellPxCount];
            var nrmZ = new float[cellPxCount];
            Array.Fill(zBuf, float.NegativeInfinity);

            float invSpan = 0.5f / radius; // maps [-radius..+radius] -> [-0.5..+0.5]

            for (int s = 0; s < submeshes.Count; s++)
            {
                var sm = submeshes[s];
                var verts = sm.Vertices;
                var idx = sm.Indices;
                var tex = sm.Albedo;
                int tw = tex.Width, th = tex.Height;
                byte[] td = tex.Data;
                float cutoff = sm.AlphaCutoff;
                var tint = sm.Tint;

                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    ref readonly var v0 = ref verts[idx[i]];
                    ref readonly var v1 = ref verts[idx[i + 1]];
                    ref readonly var v2 = ref verts[idx[i + 2]];

                    Vector3 r0 = v0.Position - center;
                    Vector3 r1 = v1.Position - center;
                    Vector3 r2 = v2.Position - center;

                    float x0 = (Vector3.Dot(r0, right) * invSpan + 0.5f) * cellSize;
                    float y0 = (0.5f - Vector3.Dot(r0, up) * invSpan) * cellSize;
                    float z0 = Vector3.Dot(r0, viewDir);

                    float x1 = (Vector3.Dot(r1, right) * invSpan + 0.5f) * cellSize;
                    float y1 = (0.5f - Vector3.Dot(r1, up) * invSpan) * cellSize;
                    float z1 = Vector3.Dot(r1, viewDir);

                    float x2 = (Vector3.Dot(r2, right) * invSpan + 0.5f) * cellSize;
                    float y2 = (0.5f - Vector3.Dot(r2, up) * invSpan) * cellSize;
                    float z2 = Vector3.Dot(r2, viewDir);

                    float area = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0);
                    if (MathF.Abs(area) < 1e-4f) continue;
                    bool backFacing = area < 0f;
                    if (backFacing && !sm.DoubleSided && !sm.IsLeafCard) continue;
                    float invArea = 1f / area;

                    int minX = Math.Clamp((int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))), 0, cellSize - 1);
                    int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))), 0, cellSize - 1);
                    int minY = Math.Clamp((int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))), 0, cellSize - 1);
                    int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))), 0, cellSize - 1);

                    for (int py = minY; py <= maxY; py++)
                    {
                        float fy = py + 0.5f;
                        for (int px = minX; px <= maxX; px++)
                        {
                            float fx = px + 0.5f;
                            float w0 = ((x1 - fx) * (y2 - fy) - (y1 - fy) * (x2 - fx)) * invArea;
                            float w1 = ((x2 - fx) * (y0 - fy) - (y2 - fy) * (x0 - fx)) * invArea;
                            float w2 = 1f - w0 - w1;
                            if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;

                            float z = w0 * z0 + w1 * z1 + w2 * z2;
                            int pIdx = py * cellSize + px;
                            if (z <= zBuf[pIdx]) continue;

                            float tu = w0 * v0.UV.X + w1 * v1.UV.X + w2 * v2.UV.X;
                            float tv = w0 * v0.UV.Y + w1 * v1.UV.Y + w2 * v2.UV.Y;
                            SampleBilinear(td, tw, th, tu, tv, out float sr, out float sg, out float sb, out float sa);
                            if (sa < cutoff) continue;

                            // Apply canopy AO in linear space so sRGB impostor brightness matches LOD0 1:1
                            float ao = Math.Clamp(w0 * v0.Color.Z + w1 * v1.Color.Z + w2 * v2.Color.Z, 0.48f, 1.1f);
                            zBuf[pIdx] = z;
                            colR[pIdx] = LinearToSrgb(Math.Clamp(SrgbToLinear(sr) * tint.X * ao, 0f, 1f));
                            colG[pIdx] = LinearToSrgb(Math.Clamp(SrgbToLinear(sg) * tint.Y * ao, 0f, 1f));
                            colB[pIdx] = LinearToSrgb(Math.Clamp(SrgbToLinear(sb) * tint.Z * ao, 0f, 1f));
                            colA[pIdx] = 1f;

                            Vector3 n = v0.Normal * w0 + v1.Normal * w1 + v2.Normal * w2;
                            if (backFacing && sm.IsLeafCard) n = -n;
                            float nl = n.Length();
                            n = nl > 1e-5f ? n / nl : viewDir;
                            if (sm.IsLeafCard)
                            {
                                // Match foliage.vert's spherical-canopy normal blend so distant impostors match LOD0 brightness seamlessly!
                                Vector3 pLocal = v0.Position * w0 + v1.Position * w1 + v2.Position * w2;
                                Vector3 canopyDir = new(pLocal.X, MathF.Max(pLocal.Y * 0.45f, 0.25f) + 0.45f, pLocal.Z);
                                float cl = canopyDir.Length();
                                if (cl > 1e-5f) canopyDir /= cl; else canopyDir = Vector3.UnitY;
                                n = Vector3.Normalize(Vector3.Lerp(n, canopyDir, 0.78f));
                                if (n.Y < 0f) n = -n;
                            }
                            nrmX[pIdx] = n.X;
                            nrmY[pIdx] = n.Y;
                            nrmZ[pIdx] = n.Z;
                        }
                    }
                }
            }

            // 4-pass RGB & Normal dilation into empty pixels inside this cell so bilinear filtering has ZERO dark fringe!
            var filled = new bool[cellPxCount];
            for (int i = 0; i < cellPxCount; i++) filled[i] = colA[i] > 0.5f;
            var nextFilled = new bool[cellPxCount];
            for (int pass = 0; pass < 4; pass++)
            {
                Array.Copy(filled, nextFilled, cellPxCount);
                for (int y = 0; y < cellSize; y++)
                {
                    for (int x = 0; x < cellSize; x++)
                    {
                        int i = y * cellSize + x;
                        if (filled[i]) continue;
                        float sr = 0, sg = 0, sb = 0, snx = 0, sny = 0, snz = 0, cnt = 0;
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            int ny = y + dy;
                            if (ny < 0 || ny >= cellSize) continue;
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx;
                                if (nx < 0 || nx >= cellSize) continue;
                                int ni = ny * cellSize + nx;
                                if (!filled[ni]) continue;
                                sr += colR[ni]; sg += colG[ni]; sb += colB[ni];
                                snx += nrmX[ni]; sny += nrmY[ni]; snz += nrmZ[ni];
                                cnt += 1f;
                            }
                        }
                        if (cnt > 0f)
                        {
                            colR[i] = sr / cnt; colG[i] = sg / cnt; colB[i] = sb / cnt;
                            var nn = new Vector3(snx, sny, snz);
                            float nnl = nn.Length();
                            if (nnl > 1e-4f) nn /= nnl; else nn = viewDir;
                            nrmX[i] = nn.X; nrmY[i] = nn.Y; nrmZ[i] = nn.Z;
                            nextFilled[i] = true;
                        }
                    }
                }
                (filled, nextFilled) = (nextFilled, filled);
            }

            // Write cell into atlas
            int ox = gx * cellSize;
            int oy = gy * cellSize;
            for (int y = 0; y < cellSize; y++)
            {
                int dstRow = (oy + y) * atlasSize + ox;
                int srcRow = y * cellSize;
                for (int x = 0; x < cellSize; x++)
                {
                    int si = srcRow + x;
                    int di = (dstRow + x) * 4;
                    albedoOut[di] = ToByte(colR[si]);
                    albedoOut[di + 1] = ToByte(colG[si]);
                    albedoOut[di + 2] = ToByte(colB[si]);
                    albedoOut[di + 3] = ToByte(colA[si]);

                    float depth01 = float.IsNegativeInfinity(zBuf[si]) ? 0f : Math.Clamp(zBuf[si] * invSpan + 0.5f, 0f, 1f);
                    normalOut[di] = ToByte(nrmX[si] * 0.5f + 0.5f);
                    normalOut[di + 1] = ToByte(nrmY[si] * 0.5f + 0.5f);
                    normalOut[di + 2] = ToByte(nrmZ[si] * 0.5f + 0.5f);
                    normalOut[di + 3] = ToByte(depth01);
                }
            }
        });

        return new BakedImpostor(albedoOut, normalOut, atlasSize, GridSize);
    }

    private static void SampleBilinear(byte[] data, int w, int h, float u, float v, out float r, out float g, out float b, out float a)
    {
        float fu = u - MathF.Floor(u);
        float fv = v - MathF.Floor(v);
        float px = fu * w - 0.5f;
        float py = fv * h - 0.5f;
        int x0 = (int)MathF.Floor(px);
        int y0 = (int)MathF.Floor(py);
        float tx = px - x0;
        float ty = py - y0;
        int ix0 = ((x0 % w) + w) % w;
        int iy0 = ((y0 % h) + h) % h;
        int ix1 = (ix0 + 1) % w;
        int iy1 = (iy0 + 1) % h;

        int i00 = (iy0 * w + ix0) * 4;
        int i10 = (iy0 * w + ix1) * 4;
        int i01 = (iy1 * w + ix0) * 4;
        int i11 = (iy1 * w + ix1) * 4;

        float w00 = (1f - tx) * (1f - ty);
        float w10 = tx * (1f - ty);
        float w01 = (1f - tx) * ty;
        float w11 = tx * ty;
        const float inv = 1f / 255f;
        r = (data[i00] * w00 + data[i10] * w10 + data[i01] * w01 + data[i11] * w11) * inv;
        g = (data[i00 + 1] * w00 + data[i10 + 1] * w10 + data[i01 + 1] * w01 + data[i11 + 1] * w11) * inv;
        b = (data[i00 + 2] * w00 + data[i10 + 2] * w10 + data[i01 + 2] * w01 + data[i11 + 2] * w11) * inv;
        a = (data[i00 + 3] * w00 + data[i10 + 3] * w10 + data[i01 + 3] * w01 + data[i11 + 3] * w11) * inv;
    }

    private static float SrgbToLinear(float c) => MathF.Pow(Math.Clamp(c, 0f, 1f), 2.2f);
    private static float LinearToSrgb(float c) => MathF.Pow(Math.Clamp(c, 0f, 1f), 1f / 2.2f);

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    private static string Sanitize(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (char c in id) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }

    private static bool TryReadCache(string path, int expectedAtlasSize, out BakedImpostor baked)
    {
        baked = default!;
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            int ver = br.ReadInt32();
            int size = br.ReadInt32();
            int grid = br.ReadInt32();
            if (ver != BakerVersion || size != expectedAtlasSize || grid != GridSize) return false;
            int expectedBytes = size * size * 4;
            var albedo = new byte[expectedBytes];
            var normal = new byte[expectedBytes];
            using var ds = new DeflateStream(fs, CompressionMode.Decompress);
            ds.ReadExactly(albedo);
            ds.ReadExactly(normal);
            baked = new BakedImpostor(albedo, normal, size, grid);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteCache(string path, BakedImpostor baked)
    {
        try
        {
            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(BakerVersion);
                bw.Write(baked.AtlasSize);
                bw.Write(baked.GridSize);
                bw.Flush();
                using var ds = new DeflateStream(fs, CompressionLevel.Fastest, leaveOpen: true);
                ds.Write(baked.AlbedoAlpha);
                ds.Write(baked.NormalDepth);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Non-fatal: cache write skipped on read-only environments
        }
    }
}
