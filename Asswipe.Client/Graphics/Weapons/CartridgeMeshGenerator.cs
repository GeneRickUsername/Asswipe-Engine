using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Graphics.Weapons;

/// <summary>
/// Receiver 2-style parametric lathe/profile-revolve generator for cartridges, spent casings, and bullets.
/// Revolves a 2D (radius, z) profile derived from <see cref="AmmoPrototype"/> around +Z and populates the engine's
/// UV0 (packed 0..1), UV1 (material slot X + per-part random Y), and UV2 (world-scale detail) channels.
/// </summary>
public static class CartridgeMeshGenerator
{
    public const int MaterialSlotCount = 3; // 0 = Brass case, 1 = Copper/Jacket bullet, 2 = Nickel primer

    public readonly record struct ProfilePoint(float Radius, float Z, int MaterialSlot, float PartRand, bool Sharp = false);
    public readonly record struct CartridgeMeshes(uint LiveMeshId, uint CasingMeshId, uint BulletMeshId);

    private static readonly Vector4 BrassColor = new(0.82f, 0.67f, 0.30f, 1f);
    private static readonly Vector4 CopperColor = new(0.76f, 0.44f, 0.24f, 1f);
    private static readonly Vector4 PrimerColor = new(0.74f, 0.75f, 0.78f, 1f);

    private static readonly Dictionary<string, CartridgeMeshes> Cache = new(StringComparer.Ordinal);

    /// <summary>Returns cached Vulkan mesh IDs for live round, spent casing, and bullet of <paramref name="ammo"/>.</summary>
    public static CartridgeMeshes GetOrBuild(VulkanMeshManager meshes, AmmoPrototype ammo, int radialSegments = 16)
    {
        if (Cache.TryGetValue(ammo.ID, out var hit) && meshes.GetMesh(hit.LiveMeshId) != null)
            return hit;

        var live = BuildLive(ammo, radialSegments);
        var casing = BuildCasing(ammo, Math.Max(8, radialSegments * 3 / 4));
        var bullet = BuildBullet(ammo, Math.Max(8, radialSegments * 3 / 4));

        uint liveId = UploadPinned(meshes, live);
        uint casingId = UploadPinned(meshes, casing);
        uint bulletId = UploadPinned(meshes, bullet);

        var bundle = new CartridgeMeshes(liveId, casingId, bulletId);
        Cache[ammo.ID] = bundle;
        return bundle;
    }

    private static uint UploadPinned(VulkanMeshManager meshes, (Vertex[] Vertices, uint[] Indices) data)
    {
        uint id = meshes.UploadDynamicMesh(data.Vertices, data.Indices);
        meshes.GetMesh(id)?.AddRef();
        return id;
    }

    /// <summary>Builds a complete live cartridge (primer + brass case + seated projectile).</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildLive(AmmoPrototype ammo, int segments = 16)
    {
        var profile = new List<ProfilePoint>(32);
        AppendCaseProfile(profile, ammo, firedPrimer: false, openMouth: false);
        AppendBulletProfile(profile, ammo, zOffset: MathF.Max(0.005f, ammo.CaseLength));
        return Revolve(profile, Math.Clamp(segments, 6, 48));
    }

    /// <summary>Builds a spent brass casing with an indented firing-pin primer strike and hollow open case mouth.</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildCasing(AmmoPrototype ammo, int segments = 12)
    {
        var profile = new List<ProfilePoint>(24);
        AppendCaseProfile(profile, ammo, firedPrimer: true, openMouth: true);
        return Revolve(profile, Math.Clamp(segments, 6, 48));
    }

    /// <summary>Builds the standalone projectile (for flying rounds or reloading inspection).</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildBullet(AmmoPrototype ammo, int segments = 12)
    {
        var profile = new List<ProfilePoint>(16);
        float rBullet = MathF.Max(0.0015f, ammo.ProjectileDiameterMm * 0.0005f);
        profile.Add(new(0f, 0f, 1, 0.55f, Sharp: true));
        profile.Add(new(rBullet * 0.92f, 0f, 1, 0.55f, Sharp: true));
        AppendBulletProfile(profile, ammo, zOffset: 0f);
        return Revolve(profile, Math.Clamp(segments, 6, 48));
    }

    private static void AppendCaseProfile(List<ProfilePoint> pts, AmmoPrototype ammo, bool firedPrimer, bool openMouth)
    {
        float caseLen = MathF.Max(0.008f, ammo.CaseLength);
        float rBody = MathF.Max(0.002f, ammo.CaseDiameter * 0.5f);
        float rBullet = MathF.Max(0.0015f, ammo.ProjectileDiameterMm * 0.0005f);
        float rNeck = ammo.NeckDiameter > 0f ? ammo.NeckDiameter * 0.5f : MathF.Min(rBody, rBullet + 0.00035f);
        float rRim = ammo.RimDiameter > 0f ? ammo.RimDiameter * 0.5f : (ammo.Rimless ? rBody : rBody * 1.14f);
        float rimThick = Math.Clamp(ammo.RimThickness > 0f ? ammo.RimThickness : 0.0013f, 0.0005f, caseLen * 0.2f);
        float rPrimer = rRim * 0.42f;

        // 1. Primer base (indented dimple on spent casings)
        pts.Add(new(0f, firedPrimer ? 0.00045f : 0f, 2, 0.78f, Sharp: true));
        pts.Add(new(rPrimer * 0.45f, firedPrimer ? 0.00025f : 0f, 2, 0.78f));
        pts.Add(new(rPrimer, 0f, 2, 0.78f, Sharp: true));

        // 2. Case head & rim
        pts.Add(new(rPrimer, 0f, 0, 0.22f, Sharp: true));
        pts.Add(new(rRim, 0f, 0, 0.22f, Sharp: true));
        pts.Add(new(rRim, rimThick, 0, 0.22f, Sharp: true));

        // 3. Extractor groove (rimless) or straight step (rimmed)
        if (ammo.Rimless)
        {
            float rGroove = rBody * 0.84f;
            float zGrooveEnd = MathF.Min(caseLen * 0.35f, rimThick + 0.0016f);
            pts.Add(new(rGroove, rimThick + 0.0003f, 0, 0.22f, Sharp: true));
            pts.Add(new(rGroove, zGrooveEnd - 0.0004f, 0, 0.22f));
            pts.Add(new(rBody, zGrooveEnd, 0, 0.22f, Sharp: true));
        }
        else
        {
            pts.Add(new(rBody, rimThick, 0, 0.22f, Sharp: true));
        }

        // 4. Case body + optional bottleneck shoulder/neck (rifle cartridges like 5.56 / 7.62)
        bool bottleneck = rBody > rNeck * 1.08f;
        if (bottleneck)
        {
            float zShStart = caseLen * Math.Clamp(ammo.ShoulderStart, 0.45f, 0.82f);
            float zShEnd = caseLen * Math.Clamp(ammo.ShoulderEnd, zShStart / caseLen + 0.05f, 0.94f);
            pts.Add(new(rBody * 0.97f, zShStart, 0, 0.22f));
            pts.Add(new(rNeck, zShEnd, 0, 0.22f));
            pts.Add(new(rNeck, caseLen, 0, 0.22f, Sharp: true));
        }
        else
        {
            pts.Add(new(rNeck, caseLen, 0, 0.22f, Sharp: true));
        }

        // 5. Open hollow mouth for spent casings
        if (openMouth)
        {
            float rInner = MathF.Max(0.0006f, rNeck - 0.0004f);
            pts.Add(new(rInner, caseLen, 0, 0.22f, Sharp: true));
            pts.Add(new(rInner, caseLen * 0.72f, 0, 0.22f));
            pts.Add(new(0f, caseLen * 0.72f, 0, 0.22f, Sharp: true));
        }
    }

    private static void AppendBulletProfile(List<ProfilePoint> pts, AmmoPrototype ammo, float zOffset)
    {
        float rBullet = MathF.Max(0.0015f, ammo.ProjectileDiameterMm * 0.0005f);
        bool spitzer = ammo.TipKind == BulletTipKind.Spitzer || (ammo.CaseLength >= 0.032f && ammo.TipKind == BulletTipKind.RoundNose);
        float bulletLen = ammo.BulletLength > 0f
            ? ammo.BulletLength
            : (spitzer ? rBullet * 4.4f : rBullet * 2.2f);

        pts.Add(new(rBullet, zOffset, 1, 0.55f, Sharp: true));
        float bearing = bulletLen * (spitzer ? 0.28f : 0.40f);
        pts.Add(new(rBullet, zOffset + bearing, 1, 0.55f));

        if (spitzer)
        {
            // Tangent ogive rifle bullet tapering to fine meplat
            const int ogiveSteps = 5;
            for (int k = 1; k <= ogiveSteps; k++)
            {
                float t = k / (float)ogiveSteps;
                float r = rBullet * MathF.Pow(1f - t * 0.92f, 0.75f);
                float z = zOffset + bearing + (bulletLen - bearing) * t;
                pts.Add(new(r, z, 1, 0.55f));
            }
            pts.Add(new(0f, zOffset + bulletLen, 1, 0.55f, Sharp: true));
        }
        else if (ammo.TipKind == BulletTipKind.HollowPoint)
        {
            pts.Add(new(rBullet * 0.85f, zOffset + bulletLen * 0.78f, 1, 0.55f));
            pts.Add(new(rBullet * 0.52f, zOffset + bulletLen, 1, 0.55f, Sharp: true));
            pts.Add(new(rBullet * 0.36f, zOffset + bulletLen, 1, 0.55f, Sharp: true));
            pts.Add(new(0f, zOffset + bulletLen * 0.78f, 1, 0.55f, Sharp: true));
        }
        else if (ammo.TipKind is BulletTipKind.FlatNose or BulletTipKind.Slug)
        {
            pts.Add(new(rBullet * 0.88f, zOffset + bulletLen * 0.82f, 1, 0.55f));
            pts.Add(new(rBullet * 0.62f, zOffset + bulletLen, 1, 0.55f, Sharp: true));
            pts.Add(new(0f, zOffset + bulletLen, 1, 0.55f, Sharp: true));
        }
        else
        {
            // Classic RoundNose ogive (9mm, .45 ACP, etc.)
            const int arcSteps = 4;
            for (int k = 1; k <= arcSteps; k++)
            {
                float a = (k / (float)arcSteps) * (MathF.PI * 0.5f);
                float r = rBullet * MathF.Cos(a);
                float z = zOffset + bearing + (bulletLen - bearing) * MathF.Sin(a);
                pts.Add(new(MathF.Max(0f, r), z, 1, 0.55f, Sharp: k == arcSteps));
            }
        }
    }

    /// <summary>Revolves a 2D (radius, z) profile around +Z into a closed counter-clockwise triangle mesh.</summary>
    public static (Vertex[] Vertices, uint[] Indices) Revolve(IReadOnlyList<ProfilePoint> profile, int segments)
    {
        if (profile.Count < 2) return ([], []);
        float minZ = profile[0].Z, maxZ = profile[0].Z;
        for (int i = 1; i < profile.Count; i++)
        {
            if (profile[i].Z < minZ) minZ = profile[i].Z;
            if (profile[i].Z > maxZ) maxZ = profile[i].Z;
        }
        float zSpan = MathF.Max(1e-5f, maxZ - minZ);

        var verts = new List<Vertex>(profile.Count * (segments + 1));
        var indices = new List<uint>((profile.Count - 1) * segments * 6);

        for (int p = 0; p < profile.Count; p++)
        {
            var cur = profile[p];
            // Compute 2D profile tangent (dr, dz) -> outward 2D normal (dz, -dr)
            float dr = 0f, dz = 0f;
            if (p > 0 && (!cur.Sharp || p == profile.Count - 1))
            {
                dr += cur.Radius - profile[p - 1].Radius;
                dz += cur.Z - profile[p - 1].Z;
            }
            if (p + 1 < profile.Count && (!cur.Sharp || p == 0))
            {
                dr += profile[p + 1].Radius - cur.Radius;
                dz += profile[p + 1].Z - cur.Z;
            }
            float nr = dz, nz = -dr;
            float nLen = MathF.Sqrt(nr * nr + nz * nz);
            if (nLen > 1e-6f) { nr /= nLen; nz /= nLen; }
            else { nr = 0f; nz = p == 0 ? -1f : 1f; }

            float v0 = Math.Clamp((cur.Z - minZ) / zSpan, 0f, 1f);
            float detailV = cur.Z * 32f;
            float detailScaleU = MathF.Max(0.002f, cur.Radius * MathF.Tau) * 32f;
            Vector2 uv1 = new(Vertex.SlotUv(cur.MaterialSlot, MaterialSlotCount).X, cur.PartRand);
            Vector4 color = cur.MaterialSlot switch { 1 => CopperColor, 2 => PrimerColor, _ => BrassColor };

            for (int s = 0; s <= segments; s++)
            {
                float u0 = s / (float)segments;
                float theta = u0 * MathF.Tau;
                float cos = MathF.Cos(theta), sin = MathF.Sin(theta);
                var pos = new Vector3(cur.Radius * cos, cur.Radius * sin, cur.Z);
                var nrm = new Vector3(nr * cos, nr * sin, nz);
                nrm = nrm.LengthSquared() > 1e-6f ? Vector3.Normalize(nrm) : Vector3.UnitZ;
                verts.Add(new Vertex
                {
                    Position = pos,
                    Normal = nrm,
                    UV0 = new Vector2(u0, v0),
                    Color = color,
                    UV1 = uv1,
                    UV2 = new Vector2(u0 * detailScaleU, detailV),
                });
            }
        }

        int ringStride = segments + 1;
        for (int p = 0; p < profile.Count - 1; p++)
        {
            if (profile[p].Radius < 1e-6f && profile[p + 1].Radius < 1e-6f) continue;
            uint rowA = (uint)(p * ringStride);
            uint rowB = (uint)((p + 1) * ringStride);
            for (int s = 0; s < segments; s++)
            {
                uint a0 = rowA + (uint)s;
                uint a1 = a0 + 1;
                uint b0 = rowB + (uint)s;
                uint b1 = b0 + 1;
                indices.Add(a0); indices.Add(b0); indices.Add(a1);
                indices.Add(a1); indices.Add(b0); indices.Add(b1);
            }
        }
        return (verts.ToArray(), indices.ToArray());
    }
}
