using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Foliage.Plants;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;
using Silk.NET.Assimp;
using Silk.NET.Vulkan;
using StbImageSharp;

namespace Asswipe.Client.Graphics.Foliage;

/// <summary>The triangles of one material of a model, before they are on the graphics card.</summary>
public sealed record FoliagePart(Vertex[] Vertices, uint[] Indices, CpuRgbaImage? Albedo, CpuRgbaImage? Normal, bool IsLeafCard, bool DoubleSided, Vector4 Tint, float Roughness);

/// <summary>
/// Multi-material <c>.glb</c> loader for planetary foliage and boulders.
/// Supports BOTH separated textures (<c>Assets/Textures/Nature/*.png</c> referenced from <see cref="FoliageSpeciesPrototype"/>)
/// AND self-contained TreeGen Studio <c>.glb</c> exports with embedded bark/leaf PBR maps and vertex colors.
/// Plants of the Plant Editor (<see cref="FoliageSpeciesPrototype.Plant"/>) are grown by <see cref="PlantModel"/> instead.
/// Automatically triggers <see cref="ImpostorBaker"/> for mid-to-far 8×8 hemi-octahedral impostors.
/// </summary>
public sealed class FoliageModelLoader : IDisposable
{
    private readonly Assimp _assimp = Assimp.GetApi();
    private readonly VulkanMeshManager _meshes;
    private readonly VulkanTextureManager _textures;
    private readonly Dictionary<string, FoliageModelAsset> _cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, PlantDesignPrototype?> _designs;
    private readonly PlantParts _parts;

    private uint _whiteTexId;
    private uint _flatNormalTexId;
    private static readonly CpuRgbaImage WhiteCpu = new(new byte[] { 255, 255, 255, 255 }, 1, 1, false, false);
    private static readonly CpuRgbaImage FlatNormalCpu = new(new byte[] { 128, 128, 255, 128 }, 1, 1, false, false);

    /// <param name="designs">Finds the design of a plant.</param>
    public FoliageModelLoader(VulkanMeshManager meshes, VulkanTextureManager textures, Func<string, PlantDesignPrototype?> designs)
    {
        _meshes = meshes;
        _textures = textures;
        _designs = designs;
        _parts = new PlantParts(meshes);
    }

    /// <summary>Lets go of a species' model, so that the next one that asks gets it made anew. The one that drew it has to release it.</summary>
    public FoliageModelAsset? Forget(string speciesId)
    {
        _cache.Remove(speciesId, out var model);
        return model;
    }

    /// <summary>Drops cached custom leaf/petal models so newly added or edited files in <see cref="PlantParts.Folder"/> are picked up.</summary>
    public void ReloadParts() => _parts.Reload();

    /// <summary>Grows a plant and puts it on the graphics card.</summary>
    public (FoliageModelAsset Model, GrownPlant Plant) Grow(FoliageSpeciesPrototype species, PlantDesignPrototype design, bool buildShadows = true)
    {
        EnsureFallbacks();
        var (plant, parts) = PlantModel.Build(design, species, _parts);
        return (Assemble(species, parts, () => PlantModel.Key(design, species, _parts), buildShadows, plant.Bones.ToArray()), plant);
    }

    /// <summary>Frees the meshes and textures of a model that nothing draws any more.</summary>
    public void Unload(FoliageModelAsset model)
    {
        foreach (uint mesh in model.Submeshes.Select(s => s.MeshId).Append(model.ShadowMeshId).Append(model.ShadowCanopyMeshId).Distinct())
            if (mesh != 0) _meshes.UnloadMesh(mesh);
        foreach (uint texture in model.Submeshes.SelectMany(s => new[] { s.AlbedoTexId, s.NormalHeightTexId }).Append(model.ImpostorAlbedoTexId).Append(model.ImpostorNormalDepthTexId).Distinct())
            if (texture != 0 && texture != _whiteTexId && texture != _flatNormalTexId) _textures.UnloadTexture(texture);
    }

    public FoliageModelAsset? GetOrLoad(FoliageSpeciesPrototype species)
    {
        if (string.IsNullOrWhiteSpace(species.ID)) return null;
        if (_cache.TryGetValue(species.ID, out var existing)) return existing;
        if (!string.IsNullOrWhiteSpace(species.Plant))
            return _designs(species.Plant) is { } design ? _cache[species.ID] = Grow(species, design).Model : null;
        if (string.IsNullOrWhiteSpace(species.ModelPath)) return null;

        string fullPath = ResolveAssetPath(species.ModelPath);
        if (!System.IO.File.Exists(fullPath))
            return null;

        EnsureFallbacks();
        var loaded = LoadInternal(species, fullPath);
        _cache[species.ID] = loaded;
        return loaded;
    }

    public IEnumerable<FoliageModelAsset> Loaded => _cache.Values;

    private void EnsureFallbacks()
    {
        if (_whiteTexId == 0)
            _whiteTexId = _textures.CreateTextureArray(new[] { WhiteCpu.Data }, 1, 1, Format.R8G8B8A8Srgb, mipmaps: false);
        if (_flatNormalTexId == 0)
            _flatNormalTexId = _textures.CreateTextureArray(new[] { FlatNormalCpu.Data }, 1, 1, Format.R8G8B8A8Unorm, mipmaps: false);
    }

    private unsafe FoliageModelAsset LoadInternal(FoliageSpeciesPrototype species, string fullPath)
    {
        Scene* scene = _assimp.ImportFile(fullPath,
            (uint)(PostProcessSteps.Triangulate | PostProcessSteps.GenerateNormals | PostProcessSteps.FlipUVs));
        if (scene == null || scene->MRootNode == null || scene->MNumMeshes == 0)
            throw new Exception($"[FoliageModelLoader] Failed to parse '{fullPath}': {_assimp.GetErrorStringS()}");

        string modelDir = Path.GetDirectoryName(fullPath) ?? string.Empty;
        float unitScale = fullPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ? 0.01f : 1f;

        var parts = new List<FoliagePart>((int)scene->MNumMeshes);

        try
        {
            for (uint m = 0; m < scene->MNumMeshes; m++)
            {
                Mesh* part = scene->MMeshes[m];
                if (part->MNumVertices == 0 || part->MNumFaces == 0) continue;

                var nodeXform = SceneNodes.GlobalOf(scene, m);
                var normXform = SceneNodes.ForNormals(nodeXform);

                Material* mat = (part->MMaterialIndex < scene->MNumMaterials) ? scene->MMaterials[part->MMaterialIndex] : null;
                string matName = ReadMaterialName(mat);

                // First pass on vertices: read positions, normals, UVs, and optional authored vertex colors (wind/AO)
                var verts = new Vertex[part->MNumVertices];
                bool hasColors = part->MColors[0] != null;
                float partMaxY = 0.01f;
                float partMaxRad = 0.01f;

                for (uint k = 0; k < part->MNumVertices; k++)
                {
                    var p = new Vector3(part->MVertices[k].X, part->MVertices[k].Y, part->MVertices[k].Z);
                    var n = part->MNormals != null
                        ? new Vector3(part->MNormals[k].X, part->MNormals[k].Y, part->MNormals[k].Z)
                        : Vector3.UnitY;

                    if (!nodeXform.IsIdentity)
                    {
                        p = Vector3.Transform(p, nodeXform);
                        n = Vector3.TransformNormal(n, normXform);
                    }
                    p *= unitScale;
                    if (n.LengthSquared() > 1e-6f) n = Vector3.Normalize(n); else n = Vector3.UnitY;

                    var uv = part->MTextureCoords[0] != null
                        ? new Vector2(part->MTextureCoords[0][k].X, part->MTextureCoords[0][k].Y)
                        : Vector2.Zero;

                    var col = hasColors
                        ? new Vector4(part->MColors[0][k].X, part->MColors[0][k].Y, part->MColors[0][k].Z, part->MColors[0][k].W)
                        : new Vector4(-1f, -1f, 0.85f, 1f);

                    verts[k] = new Vertex { Position = p, Normal = n, UV = uv, UV2 = uv, Color = col };

                    partMaxY = MathF.Max(partMaxY, p.Y);
                    partMaxRad = MathF.Max(partMaxRad, MathF.Sqrt(p.X * p.X + p.Z * p.Z));
                }

                // Synthesize organic wind sway + AO vertex colors automatically if the .glb didn't export COLOR_0
                if (!hasColors)
                {
                    for (int k = 0; k < verts.Length; k++)
                    {
                        var p = verts[k].Position;
                        float hNorm = Math.Clamp(p.Y / partMaxY, 0f, 1f);
                        float rNorm = Math.Clamp(MathF.Sqrt(p.X * p.X + p.Z * p.Z) / partMaxRad, 0f, 1f);
                        float sway = hNorm * hNorm;
                        float flutter = hNorm * (0.35f + 0.65f * rNorm);
                        float ao = Math.Clamp(0.55f + 0.25f * hNorm + 0.25f * rNorm, 0.45f, 1f);
                        verts[k].Color = new Vector4(sway, flutter, ao, 1f);
                    }
                }

                var indices = new List<uint>((int)part->MNumFaces * 3);
                for (uint f = 0; f < part->MNumFaces; f++)
                {
                    Face face = part->MFaces[f];
                    if (face.MNumIndices < 3) continue;
                    for (uint j = 0; j < face.MNumIndices; j++)
                        indices.Add(face.MIndices[j]);
                }
                if (indices.Count == 0) continue;

                // Detect whether this submesh is foliage/leaves or solid bark/rock
                bool nameSaysLeaf = matName.Contains("leaf", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("foliage", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("needle", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("frond", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("grass", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("bush", StringComparison.OrdinalIgnoreCase)
                                 || matName.Contains("canopy", StringComparison.OrdinalIgnoreCase);

                bool doubleSided = nameSaysLeaf || ReadDoubleSided(mat);

                // Resolve Albedo texture: 1) YAML external override -> 2) Embedded/referenced GLB texture -> 3) White fallback
                string? yamlAlbedo = nameSaysLeaf || species.Category is FoliageCategory.Grass or FoliageCategory.Shrub
                    ? species.LeafAlbedoPath
                    : species.BarkAlbedoPath;
                CpuRgbaImage? cpuAlbedo = LoadExternalTexture(yamlAlbedo)
                                       ?? LoadAssimpTexture(scene, mat, TextureType.BaseColor, modelDir)
                                       ?? LoadAssimpTexture(scene, mat, TextureType.Diffuse, modelDir);

                // If species has only leafAlbedoPath and this wasn't named bark, check leaf override too
                if (cpuAlbedo == null && !matName.Contains("bark", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(species.LeafAlbedoPath))
                    cpuAlbedo = LoadExternalTexture(species.LeafAlbedoPath);

                bool isLeafCard = nameSaysLeaf
                               || species.Category is FoliageCategory.Grass or FoliageCategory.Shrub
                               || (cpuAlbedo != null && cpuAlbedo.HasTransparentPixels);

                // Resolve Normal + optional Height (packed in A) texture
                string? yamlNormal = isLeafCard ? species.LeafNormalHeightPath : species.BarkNormalHeightPath;
                CpuRgbaImage? cpuNormal = LoadExternalTexture(yamlNormal)
                                       ?? LoadAssimpTexture(scene, mat, TextureType.Normals, modelDir)
                                       ?? LoadAssimpTexture(scene, mat, TextureType.Height, modelDir);

                parts.Add(new FoliagePart(verts, indices.ToArray(), cpuAlbedo, cpuNormal, isLeafCard, doubleSided || isLeafCard,
                    isLeafCard ? species.LeafTint : species.BarkTint, isLeafCard ? 0.82f : 0.88f));
            }
        }
        finally
        {
            _assimp.FreeScene(scene);
        }

        return Assemble(species, parts, () => ImpostorBaker.ComputeContentKey(
            fullPath,
            ResolveAssetPathOrNull(species.BarkAlbedoPath),
            ResolveAssetPathOrNull(species.BarkNormalHeightPath),
            ResolveAssetPathOrNull(species.LeafAlbedoPath),
            ResolveAssetPathOrNull(species.LeafNormalHeightPath)));
    }

    /// <summary>Uploads the parts of a model and works out what goes with them: bounds, shadow meshes and flat pictures for far away.</summary>
    /// <param name="contentKey">Names the flat pictures on disk. Something else has to have another key.</param>
    /// <param name="buildShadows">When false (editor drafts), skips building merged shadow meshes.</param>
    private FoliageModelAsset Assemble(FoliageSpeciesPrototype species, IReadOnlyList<FoliagePart> parts, Func<string> contentKey, bool buildShadows = true, PlantWindBone[]? windBones = null)
    {
        var submeshes = new List<FoliageSubmesh>(parts.Count);
        var bakerInputs = new List<ImpostorBaker.CpuSubmeshInput>(parts.Count);
        var solidShadowVerts = new List<Vertex>();
        var solidShadowIndices = new List<uint>();
        var canopyShadowVerts = new List<Vertex>();
        var canopyShadowIndices = new List<uint>();
        int solidSubCount = 0, canopySubCount = 0;
        uint singleSolidMeshId = 0, singleCanopyMeshId = 0;

        Vector3 minP = new(float.MaxValue), maxP = new(float.MinValue);
        Vector3 avgColorSum = Vector3.Zero;
        int avgColorCount = 0;

        foreach (var part in parts)
        {
            foreach (ref readonly var v in part.Vertices.AsSpan())
            {
                minP = Vector3.Min(minP, v.Position);
                maxP = Vector3.Max(maxP, v.Position);
            }

            uint albedoTexId = part.Albedo is { } albedo
                ? _textures.CreateTextureArray(new[] { albedo.Data }, (uint)albedo.Width, (uint)albedo.Height, Format.R8G8B8A8Srgb, mipmaps: true)
                : _whiteTexId;

            uint normalTexId = part.Normal is { } normal
                ? _textures.CreateTextureArray(new[] { normal.Data }, (uint)normal.Width, (uint)normal.Height, Format.R8G8B8A8Unorm, mipmaps: true)
                : _flatNormalTexId;

            uint meshId = _meshes.UploadDynamicMesh(part.Vertices, part.Indices);

            submeshes.Add(new FoliageSubmesh
            {
                MeshId = meshId,
                AlbedoTexId = albedoTexId,
                NormalHeightTexId = normalTexId,
                IsLeafCard = part.IsLeafCard,
                DoubleSided = part.DoubleSided,
                HasNormalMap = part.Normal != null,
                HasHeightMap = part.Normal is { HasVaryingAlpha: true },
                Roughness = part.Roughness,
                AlphaCutoff = species.AlphaCutoff,
                MaterialId = part.IsLeafCard ? species.LeafMaterialId : species.SolidMaterialId,
                Tint = part.Tint
            });

            var albedoForBake = part.Albedo ?? WhiteCpu;
            bakerInputs.Add(new ImpostorBaker.CpuSubmeshInput(part.Vertices, part.Indices, albedoForBake, part.Tint, species.AlphaCutoff, part.IsLeafCard, part.DoubleSided));

            // Sample average color for ray-traced GI hits on the shadow BLAS
            var meanRgb = AverageOpaqueColor(albedoForBake);
            avgColorSum += new Vector3(meanRgb.X * part.Tint.X, meanRgb.Y * part.Tint.Y, meanRgb.Z * part.Tint.Z);
            avgColorCount++;

            if (buildShadows)
            {
                // Split solid (trunk/bark/rock) vs leaf-card canopy shadow BLASes (reusing existing MeshId when count == 1)
                if (part.IsLeafCard)
                {
                    canopySubCount++;
                    singleCanopyMeshId = meshId;
                    Join(canopyShadowVerts, canopyShadowIndices, part);
                }
                else
                {
                    solidSubCount++;
                    singleSolidMeshId = meshId;
                    Join(solidShadowVerts, solidShadowIndices, part);
                }
            }
        }

        if (minP.X > maxP.X) { minP = Vector3.Zero; maxP = Vector3.One; }
        Vector3 boundsCenter = (minP + maxP) * 0.5f;
        float boundsRadius = 0.5f * (maxP - minP).Length();
        float boundsHeight = MathF.Max(0.2f, maxP.Y - Math.Min(0f, minP.Y));

        // Reuse existing submesh BLAS directly when there's only 1 submesh of that kind (zero extra GPU memory / BLAS builds!)
        uint shadowMeshId = !buildShadows ? 0u : (solidSubCount == 1
            ? singleSolidMeshId
            : (solidShadowIndices.Count > 0 ? _meshes.UploadDynamicMesh(solidShadowVerts.ToArray(), solidShadowIndices.ToArray()) : 0u));
        uint shadowCanopyMeshId = !buildShadows ? 0u : (canopySubCount == 1
            ? singleCanopyMeshId
            : (canopyShadowIndices.Count > 0 ? _meshes.UploadDynamicMesh(canopyShadowVerts.ToArray(), canopyShadowIndices.ToArray()) : 0u));

        // Auto-bake (or disk-cache load) 8×8 hemi-octahedral impostors whenever ImpostorDistance > 0
        uint impAlbedoId = 0, impNormalId = 0;
        if (species.ImpostorDistance > 0f && bakerInputs.Count > 0)
        {
            var baked = ImpostorBaker.GetOrBake(species, contentKey(), bakerInputs, boundsCenter, boundsRadius);
            impAlbedoId = _textures.CreateTextureArray(new[] { baked.AlbedoAlpha }, (uint)baked.AtlasSize, (uint)baked.AtlasSize, Format.R8G8B8A8Srgb, mipmaps: false);
            impNormalId = _textures.CreateTextureArray(new[] { baked.NormalDepth }, (uint)baked.AtlasSize, (uint)baked.AtlasSize, Format.R8G8B8A8Unorm, mipmaps: false);
        }

        return new FoliageModelAsset
        {
            Species = species,
            Submeshes = submeshes.ToArray(),
            ShadowMeshId = shadowMeshId,
            ShadowCanopyMeshId = shadowCanopyMeshId,
            ShadowColor = avgColorCount > 0 ? avgColorSum / avgColorCount : new Vector3(0.24f, 0.34f, 0.16f),
            BoundsCenter = boundsCenter,
            BoundsRadius = boundsRadius,
            BoundsHeight = boundsHeight,
            ImpostorAlbedoTexId = impAlbedoId,
            ImpostorNormalDepthTexId = impNormalId,
            ImpostorGridSize = ImpostorBaker.GridSize,
            WindBones = windBones
        };
    }

    private static void Join(List<Vertex> vertices, List<uint> indices, FoliagePart part)
    {
        uint first = (uint)vertices.Count;
        vertices.AddRange(part.Vertices);
        foreach (uint i in part.Indices) indices.Add(first + i);
    }

    private static string ResolveAssetPath(string relativeOrFull)
    {
        if (System.IO.File.Exists(relativeOrFull)) return relativeOrFull;
        string besideExe = Path.Combine(AppContext.BaseDirectory, relativeOrFull);
        return System.IO.File.Exists(besideExe) ? besideExe : relativeOrFull;
    }

    private static string? ResolveAssetPathOrNull(string? p)
        => string.IsNullOrWhiteSpace(p) ? null : ResolveAssetPath(p);

    private static CpuRgbaImage? LoadExternalTexture(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full = ResolveAssetPath(path);
        if (!System.IO.File.Exists(full)) return null;
        using var fs = System.IO.File.OpenRead(full);
        var img = ImageResult.FromStream(fs, ColorComponents.RedGreenBlueAlpha);
        return WrapImage(img.Data, img.Width, img.Height);
    }

    private unsafe CpuRgbaImage? LoadAssimpTexture(Scene* scene, Material* mat, TextureType type, string modelDir)
    {
        if (mat == null) return null;
        if (_assimp.GetMaterialTextureCount(mat, type) == 0) return null;

        AssimpString texPath = default;
        if (_assimp.GetMaterialTexture(mat, type, 0, &texPath, null, null, null, null, null, null) != Return.Success)
            return null;

        string raw = texPath.AsString;
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Embedded texture inside .glb ("*0", "*1", ...)
        if (raw.StartsWith('*') && int.TryParse(raw[1..], out int texIdx) && texIdx >= 0 && texIdx < (int)scene->MNumTextures)
        {
            Texture* emb = scene->MTextures[texIdx];
            if (emb == null) return null;
            if (emb->MHeight == 0)
            {
                // Compressed PNG/JPEG/WebP byte blob of length MWidth
                var blob = new byte[emb->MWidth];
                Marshal.Copy((IntPtr)emb->PcData, blob, 0, (int)emb->MWidth);
                var decoded = ImageResult.FromMemory(blob, ColorComponents.RedGreenBlueAlpha);
                return WrapImage(decoded.Data, decoded.Width, decoded.Height);
            }
            else
            {
                // Raw uncompressed BGRA texels
                int pxCount = (int)(emb->MWidth * emb->MHeight);
                var rgba = new byte[pxCount * 4];
                for (int i = 0; i < pxCount; i++)
                {
                    Texel t = emb->PcData[i];
                    rgba[i * 4] = t.R;
                    rgba[i * 4 + 1] = t.G;
                    rgba[i * 4 + 2] = t.B;
                    rgba[i * 4 + 3] = t.A;
                }
                return WrapImage(rgba, (int)emb->MWidth, (int)emb->MHeight);
            }
        }

        // Companion external texture file next to the .glb
        string candidate = Path.IsPathRooted(raw) ? raw : Path.Combine(modelDir, raw);
        return LoadExternalTexture(candidate);
    }

    private static CpuRgbaImage WrapImage(byte[] rgba, int w, int h)
    {
        bool hasTransparent = false;
        byte minA = 255, maxA = 0;
        for (int i = 3; i < rgba.Length; i += 4)
        {
            byte a = rgba[i];
            if (a < 200) hasTransparent = true;
            if (a < minA) minA = a;
            if (a > maxA) maxA = a;
        }
        return new CpuRgbaImage(rgba, w, h, hasTransparent, (maxA - minA) > 8);
    }

    private static Vector3 AverageOpaqueColor(CpuRgbaImage img)
    {
        double sr = 0, sg = 0, sb = 0, cnt = 0;
        byte[] d = img.Data;
        for (int i = 0; i + 3 < d.Length; i += 4)
        {
            if (d[i + 3] < 128) continue;
            sr += d[i]; sg += d[i + 1]; sb += d[i + 2]; cnt += 1.0;
        }
        if (cnt < 1.0) return new Vector3(0.28f, 0.36f, 0.20f);
        const float inv = 1f / 255f;
        return new Vector3((float)(sr / cnt) * inv, (float)(sg / cnt) * inv, (float)(sb / cnt) * inv);
    }

    private unsafe string ReadMaterialName(Material* mat)
    {
        if (mat == null) return string.Empty;
        AssimpString name = default;
        if (_assimp.GetMaterialString(mat, Assimp.MaterialNameBase, 0, 0, &name) == Return.Success)
            return name.AsString ?? string.Empty;
        return string.Empty;
    }

    private unsafe bool ReadDoubleSided(Material* mat)
    {
        if (mat == null) return false;
        int twoSided = 0;
        uint max = 1;
        if (_assimp.GetMaterialIntegerArray(mat, Assimp.MaterialTwosidedBase, 0, 0, &twoSided, &max) == Return.Success)
            return twoSided != 0;
        return false;
    }

    public void Dispose()
    {
        _cache.Clear();
    }
}
