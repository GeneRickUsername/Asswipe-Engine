using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Paints hits into each body's damage texture (<see cref="BodyDamageTextures"/>: R damage, G dirt, B water, A blood,
/// 512x512 on the mesh's UV0). The first hit on a body gives it a texture; the g-buffer shader then cuts, dirties, wets
/// and bloodies that body exactly where it was painted, without breaking up the instanced draw.
/// <para>
/// Painting works in the body's current pose: the mesh is skinned on the CPU (same math as the GPU), and every triangle
/// near the hit is rasterised in UV space; a texel's strength falls off with the 3D distance from the hit to the point
/// of the surface it covers. So a stroke follows the surface across UV seams and never bleeds onto a part of the UV
/// layout that is far away on the body. Only skinned meshes keep the CPU copy this needs (HumanBody and its children).
/// </para>
/// </summary>
public sealed partial class BodyDamageSystem : EntitySystem
{
    [Dependency] private BodyDamageTextures _textures = default!;
    [Dependency] private VulkanMeshManager _mesh = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    /// <summary>Hits paint damage and blood. Off: only <see cref="Paint"/> calls do.</summary>
    public bool PaintOnHit = true;

    /// <summary>A hit point further than this (m) from the skin is not painted (it hit armor or a loose collider).</summary>
    public float MaxSnapDistance = 0.2f;

    /// <summary>One channel painted around a point: <paramref name="Amount"/> (0..1) at the centre, gone at <paramref name="Radius"/> (m).</summary>
    public readonly record struct Stroke(int Channel, float Radius, float Amount);

    private Vector3[] _skinned = Array.Empty<Vector3>();
    private readonly float[] _stamp = new float[BodyDamageTextures.Size * BodyDamageTextures.Size];

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        FlushImpactPaints();
        StepBlood(deltaTime);
    }

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!PaintOnHit || ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0) return;

        // 0.15 for a scratch .. 1 for a heavy blow (about 35 damage); glancing blows leave a third of that.
        float severity = Math.Clamp(ev.Damage / 35f, 0.15f, 1f);
        if ((ev.Flags & HitFlags.Glancing) != 0) severity *= 0.35f;

        float radius = 0.03f + 0.05f * severity;
        PaintHit(ev.Target, ev.Point,
            new Stroke(BodyDamageTextures.ChannelDamage, radius, 0.45f + 0.55f * severity),
            new Stroke(BodyDamageTextures.ChannelBlood, radius * 1.7f, 0.3f + 0.7f * severity));
    }

    /// <summary>Impact damage that marks the skin in full (bruised and scraped): a fall or slam this hard leaves the darkest mark.</summary>
    public float ImpactFullDamage = 30f;

    /// <summary>
    /// A body slammed into a surface (a ragdoll landing, an air roll into the ground or a wall): bruise and scrape the
    /// skin where it met the surface, scaled by how hard it hit along the surface's normal (the damage), plus a scuff of
    /// dirt from the surface. Wider than a blow, since a flat surface meets a larger patch of skin. No blood here.
    /// </summary>
    [Event]
    public void OnRagdollImpact(ref RagdollImpactEvent ev)
    {
        if (!PaintOnHit || ev.Damage <= 0f) return;
        if (!PaintImpact(ev)) _pendingImpactPaints.Add((ev, 4));
    }

    // The skin drawn (and skinned here) can be a frame or two behind a body moving fast, so a slam's point can be off it
    // for a moment: the mark waits for the skin to catch up.
    private readonly List<(RagdollImpactEvent Impact, int FramesLeft)> _pendingImpactPaints = new();

    private void FlushImpactPaints()
    {
        for (int i = _pendingImpactPaints.Count - 1; i >= 0; i--)
        {
            var (impact, left) = _pendingImpactPaints[i];
            if (PaintImpact(impact) || left <= 1 || !impact.Target.IsAlive()) _pendingImpactPaints.RemoveAt(i);
            else _pendingImpactPaints[i] = (impact, left - 1);
        }
    }

    private bool PaintImpact(in RagdollImpactEvent ev)
    {
        float severity = Math.Clamp(ev.Damage / MathF.Max(1f, ImpactFullDamage), 0.1f, 1f);
        float radius = 0.05f + 0.07f * severity;
        if (!PaintHit(ev.Target, ev.Point, ImpactMaxSnapDistance,
                new Stroke(BodyDamageTextures.ChannelDamage, radius, 0.3f + 0.6f * severity),
                new Stroke(BodyDamageTextures.ChannelDirt, radius * 1.4f, 0.2f + 0.4f * severity)))
            return false;
        LastImpactPaint = (ev.Target, ev.Bone, severity);
        return true;
    }

    /// <summary>An impact's point is on the surface the body hit, a little off the skin where the body is thick (a bone
    /// collider's centre is projected onto the surface), so it may snap this far (m).</summary>
    public float ImpactMaxSnapDistance = 0.3f;

    /// <summary>How far the last <see cref="PaintHit(Entity, Vector3D{double}, Stroke[])"/> point was from the skin (m; tests).</summary>
    public float LastSnapDistance;

    /// <summary>Last impact painted onto a body (tests).</summary>
    public (Entity Target, string Bone, float Severity)? LastImpactPaint;

    /// <summary>
    /// Paints <paramref name="strokes"/> where <paramref name="worldPoint"/> meets the body: the point first snaps to
    /// the nearest skin vertex (hits land on bone colliders, which sit a little inside or outside the skin). Returns
    /// false when the entity has no paintable mesh or the point is more than <see cref="MaxSnapDistance"/> off the skin.
    /// </summary>
    public bool PaintHit(Entity entity, Vector3D<double> worldPoint, params Stroke[] strokes) =>
        PaintHit(entity, worldPoint, MaxSnapDistance, strokes);

    /// <summary><see cref="PaintHit(Entity, Vector3D{double}, Stroke[])"/> with its own snap distance (m).</summary>
    public bool PaintHit(Entity entity, Vector3D<double> worldPoint, float maxSnap, params Stroke[] strokes)
    {
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        Vector3 local = Vector3.Transform(Relative(entity, worldPoint), toLocal);
        int nearest = NearestVertex(local, mesh.SkinSourceVertices!.Length, out float distance);
        LastSnapDistance = distance * scale;
        if (nearest < 0 || distance * scale > maxSnap) return false;
        PaintLocal(entity, mesh, _skinned[nearest], scale, strokes);
        return true;
    }

    /// <summary>Paints <paramref name="strokes"/> around <paramref name="worldPoint"/> as it is (no snapping to the skin).</summary>
    public bool Paint(Entity entity, Vector3D<double> worldPoint, params Stroke[] strokes)
    {
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        PaintLocal(entity, mesh, Vector3.Transform(Relative(entity, worldPoint), toLocal), scale, strokes);
        return true;
    }

    /// <summary>Sets one channel over the whole body (dirt after a roll in the mud, soaked by rain, washed clean).</summary>
    public bool Fill(Entity entity, int channel, float amount)
    {
        if (!TryPrepare(entity, out _, out _, out _)) return false;
        Span<byte> pixels = _textures.Acquire(entity);
        byte value = (byte)Math.Clamp(amount * 255f + 0.5f, 0f, 255f);
        for (int i = channel; i < pixels.Length; i += 4) pixels[i] = value;
        _textures.MarkDirty(entity, 0, 0, BodyDamageTextures.Size, BodyDamageTextures.Size);
        return true;
    }

    /// <summary>Removes the body's damage texture.</summary>
    public void Clear(Entity entity) => _textures.Release(entity);

    /// <summary>World position of the skin vertex nearest to <paramref name="worldPoint"/> (current pose), if the body is paintable.</summary>
    public bool TrySnapToSkin(Entity entity, Vector3D<double> worldPoint, out Vector3D<double> onSkin)
    {
        onSkin = worldPoint;
        if (!TryPrepare(entity, out var mesh, out var toLocal, out _)) return false;
        int nearest = NearestVertex(Vector3.Transform(Relative(entity, worldPoint), toLocal), mesh.SkinSourceVertices!.Length, out _);
        if (nearest < 0) return false;
        ref readonly var transform = ref entity.Get<TransformComponent>();
        Matrix4x4 rotScale = transform.WorldMatrix.ToFloat() with { M41 = 0f, M42 = 0f, M43 = 0f };
        Vector3 offset = Vector3.Transform(_skinned[nearest], rotScale);
        onSkin = transform.WorldMatrix.GetTranslation() + new Vector3D<double>(offset.X, offset.Y, offset.Z);
        return true;
    }

    // =========================================================================================================
    // Painting
    // =========================================================================================================

    /// <summary>Skins the body's mesh into <see cref="_skinned"/> and builds the world-to-mesh transform.</summary>
    private bool TryPrepare(Entity entity, out VulkanMeshAsset mesh, out Matrix4x4 toLocal, out float scale)
    {
        mesh = null!;
        toLocal = Matrix4x4.Identity;
        scale = 1f;
        if (!entity.IsAlive() || !entity.Has<RenderMeshComponent>() || !entity.Has<TransformComponent>()) return false;

        var asset = _mesh.GetMesh(entity.Get<RenderMeshComponent>().MeshId);
        if (asset?.SkinSourceVertices is not { Length: > 0 } vertices || asset.SkinSourceIndices is not { Length: >= 3 }) return false;
        mesh = asset;

        if (_skinned.Length < vertices.Length) _skinned = new Vector3[vertices.Length];
        Span<Vector3> skinned = _skinned.AsSpan(0, vertices.Length);
        Matrix4x4[]? palette = null;
        if (entity.Has<SkinnedMeshComponent>())
        {
            ref readonly var skin = ref entity.Get<SkinnedMeshComponent>();
            if (skin.PaletteValid && skin.FinalBoneMatrices is { Length: > 0 }) palette = skin.FinalBoneMatrices;
        }
        if (palette != null)
            SkinnedBlasCache.Skin(vertices, palette, skinned);
        else
            for (int i = 0; i < vertices.Length; i++) skinned[i] = vertices[i].Position; // bind pose, as the GPU draws it then

        // Rotation and scale only: the translation is taken off in double precision first (Relative).
        Matrix4x4 rotScale = entity.Get<TransformComponent>().WorldMatrix.ToFloat() with { M41 = 0f, M42 = 0f, M43 = 0f };
        if (!Matrix4x4.Invert(rotScale, out toLocal)) return false;
        scale = MathF.Max(new Vector3(rotScale.M11, rotScale.M12, rotScale.M13).Length(), 1e-4f);
        return true;
    }

    private static Vector3 Relative(Entity entity, Vector3D<double> worldPoint)
        => (worldPoint - entity.Get<TransformComponent>().WorldMatrix.GetTranslation()).ToFloat();

    private int NearestVertex(Vector3 local, int count, out float distance)
    {
        int best = -1;
        float bestSq = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float d = Vector3.DistanceSquared(_skinned[i], local);
            if (d < bestSq) { bestSq = d; best = i; }
        }
        distance = MathF.Sqrt(bestSq);
        return best;
    }

    private void PaintLocal(Entity entity, VulkanMeshAsset mesh, Vector3 center, float scale, Stroke[] strokes)
    {
        Vertex[] vertices = mesh.SkinSourceVertices!;
        uint[] indices = mesh.SkinSourceIndices!;
        Span<byte> pixels = _textures.Acquire(entity);
        const int size = BodyDamageTextures.Size;

        foreach (var stroke in strokes)
        {
            if (stroke.Amount <= 0f || stroke.Radius <= 0f || (uint)stroke.Channel > 3u) continue;
            float radius = stroke.Radius / scale; // mesh units

            // 1. Stamp: the strongest coverage of each texel over all triangles (max, so texels on the shared edge of two
            //    triangles are not counted twice).
            int sx0 = size, sy0 = size, sx1 = 0, sy1 = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                uint ia = indices[t], ib = indices[t + 1], ic = indices[t + 2];
                if (ia >= vertices.Length || ib >= vertices.Length || ic >= vertices.Length) continue;
                Vector3 pa = _skinned[ia], pb = _skinned[ib], pc = _skinned[ic];

                // Every point of the triangle is within its longest edge of a corner.
                float longest = MathF.Sqrt(MathF.Max(Vector3.DistanceSquared(pa, pb), MathF.Max(Vector3.DistanceSquared(pb, pc), Vector3.DistanceSquared(pc, pa))));
                float nearestCorner = MathF.Sqrt(MathF.Min(Vector3.DistanceSquared(pa, center), MathF.Min(Vector3.DistanceSquared(pb, center), Vector3.DistanceSquared(pc, center))));
                if (nearestCorner > radius + longest) continue;

                RasterizeTriangle(vertices[ia].UV0 * size, vertices[ib].UV0 * size, vertices[ic].UV0 * size, pa, pb, pc,
                    center, radius, ref sx0, ref sy0, ref sx1, ref sy1);
            }
            if (sx0 >= sx1 || sy0 >= sy1) continue;

            // 2. Add the stamp into the channel and clear it for the next stroke.
            for (int y = sy0; y < sy1; y++)
            {
                for (int x = sx0; x < sx1; x++)
                {
                    int i = y * size + x;
                    float f = _stamp[i];
                    if (f <= 0f) continue;
                    _stamp[i] = 0f;
                    float noise = 0.7f + 0.3f * Hash(x, y, stroke.Channel);
                    int p = i * 4 + stroke.Channel;
                    pixels[p] = (byte)Math.Min(255f, pixels[p] + stroke.Amount * f * noise * 255f);
                }
            }
            _textures.MarkDirty(entity, sx0, sy0, sx1, sy1);
        }
    }

    /// <summary>
    /// Writes into <see cref="_stamp"/> the falloff of every texel covered by the UV triangle (a, b, c), plus up to
    /// 0.75 texel outside its edges so filtering doesn't pull unpainted texels in along UV seams.
    /// </summary>
    private void RasterizeTriangle(Vector2 a, Vector2 b, Vector2 c, Vector3 pa, Vector3 pb, Vector3 pc,
        Vector3 center, float radius, ref int sx0, ref int sy0, ref int sx1, ref int sy1)
    {
        const int size = BodyDamageTextures.Size;
        const float dilate = 0.75f;

        float area = Cross(b - a, c - a);
        if (MathF.Abs(area) < 1e-6f) return;
        float sign = MathF.Sign(area);

        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - dilate));
        int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - dilate));
        int x1 = Math.Min(size, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + dilate) + 1);
        int y1 = Math.Min(size, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + dilate) + 1);
        if (x0 >= x1 || y0 >= y1) return;

        float lenBC = MathF.Max((c - b).Length(), 1e-6f), lenCA = MathF.Max((a - c).Length(), 1e-6f), lenAB = MathF.Max((b - a).Length(), 1e-6f);
        float radiusSq = radius * radius;

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                // Signed edge functions, positive inside whatever the winding.
                float wa = Cross(c - b, p - b) * sign;
                float wb = Cross(a - c, p - c) * sign;
                float wc = Cross(b - a, p - a) * sign;
                if (wa < -dilate * lenBC || wb < -dilate * lenCA || wc < -dilate * lenAB) continue;

                wa = MathF.Max(wa, 0f); wb = MathF.Max(wb, 0f); wc = MathF.Max(wc, 0f);
                float sum = wa + wb + wc;
                if (sum <= 0f) continue;
                Vector3 surface = (pa * wa + pb * wb + pc * wc) / sum;

                float dSq = Vector3.DistanceSquared(surface, center);
                if (dSq >= radiusSq) continue;
                float f = 1f - MathF.Sqrt(dSq) / radius;
                f = f * f * (3f - 2f * f);

                int i = y * size + x;
                if (f > _stamp[i]) _stamp[i] = f;
                if (x < sx0) sx0 = x;
                if (y < sy0) sy0 = y;
                if (x + 1 > sx1) sx1 = x + 1;
                if (y + 1 > sy1) sy1 = y + 1;
            }
        }
    }

    private static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;

    /// <summary>Stable 0..1 noise per texel, so a stroke's edge is ragged instead of a perfect circle.</summary>
    private static float Hash(int x, int y, int channel)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + channel * 1274126177);
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFF) / 65535f;
    }
}
