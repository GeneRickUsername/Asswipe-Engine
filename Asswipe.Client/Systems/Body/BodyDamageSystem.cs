using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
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
/// Paints hits into each body's damage texture (<see cref="BodyDamageTextures"/>: R damage, G dirt, B fluid amount,
/// A fluid type, 512x512 on the mesh's UV0). The first hit on a body gives it a texture; the g-buffer shader then cuts,
/// dirties, wets and bloodies that body exactly where it was painted, without breaking up the instanced draw.
/// <para>
/// Fluid (blood from a cut, water) fills each texel only up to what it can still hold: what is already there (blood that
/// ran down from a wound, earlier paint) is checked on the GPU, and what does not fit comes back a frame or two later and
/// is thrown off the skin as drops (<see cref="ParticleSystem"/>), which pool on the ground.
/// </para>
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

    /// <summary>The damage textures this paints into (tests, debug).</summary>
    public BodyDamageTextures Textures => _textures;

    /// <summary>Hits paint damage and blood. Off: only <see cref="Paint"/> calls do.</summary>
    public bool PaintOnHit = true;

    /// <summary>Maximum distance from camera (m) to run expensive CPU mesh skinning &amp; 512x512 decal rasterization on NPC hits.</summary>
    public float DetailPaintRange = 12f;

    private bool WithinDetailRange(Entity entity)
    {
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        if (eye == default || !entity.IsAlive() || !entity.Has<TransformComponent>()) return true;
        if (entity.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() && entity.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled) return true;
        double d2 = (entity.Get<TransformComponent>().Position - eye).LengthSquared;
        if (d2 > (double)DetailPaintRange * DetailPaintRange) return false;
        // Avoid thrashing the 32-layer BodyDamageTextures pool when 300 NPCs bleed simultaneously: keep far layers for hero proximity (< 8 m).
        if (_textures.ActiveBodies >= BodyDamageTextures.MaxBodies - 4 && d2 > 8.0 * 8.0) return false;
        return true;
    }

    /// <summary>A hit point further than this (m) from the skin is not painted (it hit armor or a loose collider).</summary>
    public float MaxSnapDistance = 0.2f;

    /// <summary>
    /// One channel painted around a point: <paramref name="Amount"/> (0..1) at the centre, gone at <paramref name="Radius"/>
    /// (m). On <see cref="BodyDamageTextures.ChannelFluid"/> it adds that much <paramref name="Fluid"/> (a full film at 1).
    /// </summary>
    public readonly record struct Stroke(int Channel, float Radius, float Amount, byte Fluid = BodyDamageTextures.FluidNone)
    {
        /// <summary>Blood around the point: a full film at <paramref name="amount"/> 1.</summary>
        public static Stroke Blood(float radius, float amount) => new(BodyDamageTextures.ChannelFluid, radius, amount, BodyDamageTextures.FluidBlood);
        /// <summary>Water around the point: soaked through at <paramref name="amount"/> 1.</summary>
        public static Stroke Water(float radius, float amount) => new(BodyDamageTextures.ChannelFluid, radius, amount, BodyDamageTextures.FluidWater);
        /// <summary>Thick mud coating (top layer — automatically demotes existing blood underneath into bottom layer).</summary>
        public static Stroke Mud(float radius, float amount) => new(BodyDamageTextures.ChannelFluid, radius, amount, BodyDamageTextures.FluidMud);
        /// <summary>Mud painted directly into the bottom coating layer (pairs with Water on top for wet MGS Delta swamp mud).</summary>
        public static Stroke BottomMud(float radius, float amount) => new(BodyDamageTextures.ChannelDirt, radius, amount, BodyDamageTextures.FluidMud);
        /// <summary>Dry earthy dirt / dust coating in the bottom layer.</summary>
        public static Stroke Dirt(float radius, float amount) => new(BodyDamageTextures.ChannelDirt, radius, amount, BodyDamageTextures.FluidDirt);
        /// <summary>Snow clump coating in the bottom layer.</summary>
        public static Stroke Snow(float radius, float amount) => new(BodyDamageTextures.ChannelDirt, radius, amount, BodyDamageTextures.FluidSnow);
        /// <summary>Ash / soot coating in the bottom layer.</summary>
        public static Stroke Ash(float radius, float amount) => new(BodyDamageTextures.ChannelDirt, radius, amount, BodyDamageTextures.FluidAsh);
        /// <summary>Oil / sludge coating on top.</summary>
        public static Stroke Oil(float radius, float amount) => new(BodyDamageTextures.ChannelFluid, radius, amount, BodyDamageTextures.FluidOil);
    }

    // One scratch mesh shared by wound, landing and paint queries. Palettes mutate in place.
    private Vertex[]? _preparedVertices;
    private uint[]? _preparedIndices;
    private Matrix4x4[] _preparedPalette = [];
    private const int BlockIndices = 32 * 3;
    private (Vector3 Min, Vector3 Max)[] _bounds = [];

    private void BoundTriangles(uint[] indices, int count)
    {
        int blocks = (indices.Length + BlockIndices - 1) / BlockIndices;
        if (_bounds.Length < blocks) _bounds = new (Vector3, Vector3)[blocks];
        for (int block = 0; block < blocks; block++)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            int end = Math.Min(indices.Length, (block + 1) * BlockIndices);
            for (int i = block * BlockIndices; i < end; i++)
            {
                uint v = indices[i];
                if (v >= count) continue;
                min = Vector3.Min(min, _skinned[v]);
                max = Vector3.Max(max, _skinned[v]);
            }
            _bounds[block] = (min, max);
        }
    }

    private Vector3[] _skinned = Array.Empty<Vector3>();
    private readonly float[] _stamp = new float[BodyDamageTextures.Size * BodyDamageTextures.Size];

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        FlushImpactPaints();
        StepBlood(deltaTime);
    }

    /// <summary>
    /// Damage texture R is how deep the flesh is hurt: 0..1 over <see cref="DamageDepthMeters"/> (the g-buffer pushes the
    /// normals in by it, and shades a shallow hurt as a purple bruise and a deep one as open red flesh). Bruises add up:
    /// enough blows to one spot split it open.
    /// </summary>
    public const float DamageDepthMeters = 0.02f;

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        if (!PaintOnHit || ev.Damage <= 0f || (ev.Flags & HitFlags.Blocked) != 0 || !WithinDetailRange(ev.Target)) return;

        // How hard the blow was, from the damage it did (which already carries the attacker's strength, the blow's speed
        // and the effective mass behind it): 1 for a heavy blow (PaintFullDamage), in proportion below it and on past it
        // up to MaxPaintSeverity, so a strong fighter's punch bruises deeper and wider than a weak one's. Glancing blows
        // leave a third of that.
        float severity = ev.Damage / MathF.Max(1f, PaintFullDamage);
        if ((ev.Flags & HitFlags.Glancing) != 0) severity *= 0.35f;
        severity = MathF.Min(severity, MaxPaintSeverity);
        if (severity < MinPaintSeverity) return;
        // Depth follows the force; the width grows slower (a harder blow from the same fist is not a bigger fist).
        float spread = MathF.Sqrt(severity);
        float open = MathF.Min(severity, 1f);
        LastHitSeverity = severity;

        switch (ev.Wound)
        {
            case WoundKind.Hacking:
            {
                // An open cut along the edge's travel, bruised at its lips, bloodied around it.
                float length = CirculationSystem.CutLength(ev.Damage) * ((ev.Flags & HitFlags.Glancing) != 0 ? 0.5f : 1f);
                Vector3 axis = ev.CutAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(ev.CutAxis) : Vector3.UnitX;
                var half = (axis * (length * 0.5f)).ToDouble();
                Stroke[] strokes =
                [
                    new Stroke(BodyDamageTextures.ChannelDamage, 0.022f + 0.01f * spread, 0.12f * spread),
                    new Stroke(BodyDamageTextures.ChannelDamage, 0.006f + 0.008f * spread, 0.25f + 0.75f * severity),
                    Stroke.Blood(0.025f + 0.02f * spread, 0.35f + 0.55f * open)
                ];
                PaintHit(ev.Target, ev.Point - half, ev.Point + half, strokes);
                PaintWornClothing(ev.Target, ev.Point - half, ev.Point + half, maxSnap: 0.14f, strokes);
                break;
            }
            case WoundKind.Piercing:
            {
                // A small deep hole with a bruised ring.
                Stroke[] strokes =
                [
                    new Stroke(BodyDamageTextures.ChannelDamage, 0.03f + 0.015f * spread, 0.15f * spread),
                    new Stroke(BodyDamageTextures.ChannelDamage, 0.01f + 0.01f * spread, 0.35f + 0.65f * severity),
                    Stroke.Blood(0.03f + 0.02f * spread, 0.3f + 0.4f * open)
                ];
                PaintHit(ev.Target, ev.Point, strokes);
                PaintWornClothing(ev.Target, ev.Point, ev.Point, maxSnap: 0.14f, strokes);
                break;
            }
            default:
            {
                // A bruise: as deep as the blow was hard, no blood. Repeated blows deepen it into open flesh, and a blow
                // past a heavy one (a very strong fighter) can split the skin on its own.
                Stroke[] strokes = [new Stroke(BodyDamageTextures.ChannelDamage, 0.03f + 0.05f * spread, BruiseDepthPerSeverity * severity)];
                PaintHit(ev.Target, ev.Point, strokes);
                PaintWornClothing(ev.Target, ev.Point, ev.Point, maxSnap: 0.12f, strokes);
                break;
            }
        }
    }

    /// <summary>Damage of a heavy blow: it paints at full severity (1). Lighter blows paint in proportion.</summary>
    public float PaintFullDamage = 35f;
    /// <summary>Strongest a single blow paints, in heavy blows (a superhuman's punch).</summary>
    public float MaxPaintSeverity = 2f;
    /// <summary>Blows lighter than this (in heavy blows) leave no mark.</summary>
    public float MinPaintSeverity = 0.02f;
    /// <summary>Damage-map depth (R) a bruise reaches per heavy blow: a baseline fist (about 10 damage) bruises to about 0.11; past about 0.3 a bruise opens.</summary>
    public float BruiseDepthPerSeverity = 0.4f;
    /// <summary>Severity of the last blow painted (tests, debug).</summary>
    public float LastHitSeverity;

    private static readonly QueryDescription WornClothQuery = new QueryDescription().WithAll<WornClothComponent, RenderMeshComponent, TransformComponent>();
    private readonly List<Entity> _wornClothHits = new();

    /// <summary>
    /// Propagates localized cuts, punctures, blood, and impact scuffs onto any worn soft clothing meshes
    /// (<see cref="WornClothComponent"/>) whose skinned 3D surface sits within <paramref name="maxSnap"/> meters of
    /// the hit — handles both body-hugging cloth and loose/flared hems, sleeves, and mail skirts!
    /// </summary>
    internal void PaintWornClothing(Entity target, Vector3D<double> worldA, Vector3D<double> worldB, float maxSnap, params Stroke[] strokes)
    {
        _wornClothHits.Clear();
        Core.World.Query(in WornClothQuery, (Entity cloth, ref WornClothComponent worn) =>
        {
            if (worn.Skin == target) _wornClothHits.Add(cloth);
        });
        for (int i = 0; i < _wornClothHits.Count; i++)
        {
            var cloth = _wornClothHits[i];
            if (worldA == worldB) PaintHit(cloth, worldA, maxSnap, strokes);
            else PaintHit(cloth, worldA, worldB, maxSnap, strokes);
        }
    }

    /// <summary>Collects all live <see cref="WornClothComponent"/> visual meshes worn by <paramref name="target"/>.</summary>
    internal void CollectWornClothing(Entity target, List<Entity> dst)
    {
        dst.Clear();
        Core.World.Query(in WornClothQuery, (Entity cloth, ref WornClothComponent worn) =>
        {
            if (worn.Skin == target) dst.Add(cloth);
        });
    }

    /// <summary>
    /// Paints wet MGS Delta-style mud (Bottom = Mud + Top = Water) onto both skin and worn clothing at a ground contact
    /// point. As Top Water evaporates on the GPU, the mud transitions smoothly from dark glossy swamp mud to cracked matte dry mud.
    /// </summary>
    public bool PaintWetMud(Entity target, Vector3D<double> worldPoint, float radius, float mudAmount, float waterAmount, float maxSnap = 0.28f)
    {
        Stroke[] strokes = waterAmount > 0.01f
            ? [Stroke.BottomMud(radius, mudAmount), Stroke.Water(radius * 1.15f, waterAmount)]
            : [Stroke.Mud(radius, mudAmount)];
        bool ok = PaintHit(target, worldPoint, maxSnap, strokes);
        PaintWornClothing(target, worldPoint, worldPoint, maxSnap + 0.08f, strokes);
        return ok;
    }

    /// <summary>
    /// Immersion wash at a submerged contact point: <paramref name="fluid"/> (Water, Blood, Oil, etc.) rinses away
    /// conflicting top and bottom coatings on both skin and worn clothing, leaving that fluid behind.
    /// </summary>
    public bool WashAt(Entity target, Vector3D<double> worldPoint, float radius, byte fluid, float amount, float maxSnap = 0.35f)
    {
        if (fluid == BodyDamageTextures.FluidNone || amount <= 0f) return false;
        Stroke[] strokes = [new Stroke(BodyDamageTextures.ChannelFluid, radius, amount, fluid)];
        bool ok = PaintHit(target, worldPoint, maxSnap, strokes);
        if (ok) _textures.MarkWashOnUpload(target);
        _wornClothHits.Clear();
        CollectWornClothing(target, _wornClothHits);
        for (int i = 0; i < _wornClothHits.Count; i++)
        {
            var cloth = _wornClothHits[i];
            if (PaintHit(cloth, worldPoint, maxSnap + 0.08f, strokes))
                _textures.MarkWashOnUpload(cloth);
        }
        return ok;
    }

    /// <summary>
    /// Paints <paramref name="strokes"/> along a cut from <paramref name="worldA"/> to <paramref name="worldB"/>, both
    /// snapped to the skin (see <see cref="PaintHit(Entity, Vector3D{double}, Stroke[])"/>).
    /// </summary>
    public bool PaintHit(Entity entity, Vector3D<double> worldA, Vector3D<double> worldB, params Stroke[] strokes) =>
        PaintHit(entity, worldA, worldB, MaxSnapDistance, strokes);

    /// <summary><see cref="PaintHit(Entity, Vector3D{double}, Vector3D{double}, Stroke[])"/> with its own snap distance (m).</summary>
    public bool PaintHit(Entity entity, Vector3D<double> worldA, Vector3D<double> worldB, float maxSnap, params Stroke[] strokes)
    {
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        int count = mesh.SkinSourceVertices!.Length;
        Vector3 a = Vector3.Transform(Relative(entity, worldA), toLocal), b = Vector3.Transform(Relative(entity, worldB), toLocal);
        Vector3 mid = (a + b) * 0.5f;
        int nm = NearestVertex(mid, count, out float distance);
        if (nm < 0 || distance * scale > maxSnap) return false;
        // The cut keeps its length and direction, moved onto the skin; each end then settles onto the nearest skin.
        Vector3 shift = _skinned[nm] - mid;
        int na = NearestVertex(a + shift, count, out float da), nb = NearestVertex(b + shift, count, out float db);
        Vector3 sa = na >= 0 && da * scale < 0.03f ? _skinned[na] : a + shift;
        Vector3 sb = nb >= 0 && db * scale < 0.03f ? _skinned[nb] : b + shift;
        PaintLocal(entity, mesh, sa, sb, scale, strokes);
        return true;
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
        if (!PaintOnHit || ev.Damage <= 0f || !WithinDetailRange(ev.Target)) return;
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
        Stroke[] impactStrokes =
        [
            new Stroke(BodyDamageTextures.ChannelDamage, radius, 0.1f + 0.25f * severity),
            new Stroke(BodyDamageTextures.ChannelDirt, radius * 1.4f, 0.2f + 0.4f * severity)
        ];
        if (!PaintHit(ev.Target, ev.Point, ImpactMaxSnapDistance, impactStrokes))
            return false;
        PaintWornClothing(ev.Target, ev.Point, ev.Point, maxSnap: 0.18f, impactStrokes);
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
        PaintLocal(entity, mesh, _skinned[nearest], _skinned[nearest], scale, strokes);
        return true;
    }

    /// <summary>Paints <paramref name="strokes"/> around <paramref name="worldPoint"/> as it is (no snapping to the skin).</summary>
    public bool Paint(Entity entity, Vector3D<double> worldPoint, params Stroke[] strokes)
    {
        if (!TryPrepare(entity, out var mesh, out var toLocal, out float scale)) return false;
        var local = Vector3.Transform(Relative(entity, worldPoint), toLocal);
        PaintLocal(entity, mesh, local, local, scale, strokes);
        return true;
    }

    /// <summary>
    /// Sets damage or dirt over the whole body (dirt after a roll in the mud, scrubbed clean). For fluid use
    /// <see cref="FillFluid"/>.
    /// </summary>
    public bool Fill(Entity entity, int channel, float amount)
    {
        if (channel is BodyDamageTextures.ChannelFluid or BodyDamageTextures.ChannelFluidType)
            return FillFluid(entity, amount > 0f ? BodyDamageTextures.FluidWater : BodyDamageTextures.FluidNone, amount);
        if ((uint)channel > 3u || !TryPrepare(entity, out _, out _, out _)) return false;
        Span<byte> pixels = _textures.Acquire(entity);
        byte value = (byte)Math.Clamp(amount * 255f + 0.5f, 0f, 255f);
        for (int i = channel; i < pixels.Length; i += 4) pixels[i] = value;
        if (channel == BodyDamageTextures.ChannelDirt)
            _textures.SetBottomOnUpload(entity);
        _textures.MarkDirty(entity, 0, 0, BodyDamageTextures.Size, BodyDamageTextures.Size);
        return true;
    }

    /// <summary>
    /// Covers the whole body in one fluid, replacing whatever fluid was on it (soaked by rain), or washes it clean
    /// (<paramref name="amount"/> 0 or <see cref="BodyDamageTextures.FluidNone"/>): the blood still running stops too.
    /// </summary>
    public bool FillFluid(Entity entity, byte fluid, float amount)
    {
        if (!TryPrepare(entity, out _, out _, out _)) return false;
        Span<byte> pixels = _textures.Acquire(entity);
        byte value = fluid == BodyDamageTextures.FluidNone ? (byte)0 : (byte)Math.Clamp(amount * 255f + 0.5f, 0f, 255f);
        byte type = value == 0 ? BodyDamageTextures.FluidNone : fluid;
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i + BodyDamageTextures.ChannelFluid] = value; pixels[i + BodyDamageTextures.ChannelFluidType] = type; }
        _bloodPass.ResetLayer(_textures.IndexOf(entity)); // the running blood goes with it
        _textures.SetFluidOnUpload(entity);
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
        if (_preparedVertices != vertices || _preparedIndices != asset.SkinSourceIndices ||
            !palette.AsSpan().SequenceEqual(_preparedPalette))
        {
            if (palette != null)
                SkinnedBlasCache.Skin(vertices, palette, skinned);
            else
                for (int i = 0; i < vertices.Length; i++) skinned[i] = vertices[i].Position;

            BoundTriangles(asset.SkinSourceIndices, vertices.Length);
            _preparedVertices = vertices;
            _preparedIndices = asset.SkinSourceIndices;
            if (_preparedPalette.Length != (palette?.Length ?? 0))
                _preparedPalette = new Matrix4x4[palette?.Length ?? 0];
            palette.AsSpan().CopyTo(_preparedPalette);
        }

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

    /// <summary>Paints around the segment <paramref name="center"/>..<paramref name="centerB"/> (equal: a point), mesh space.</summary>
    private void PaintLocal(Entity entity, VulkanMeshAsset mesh, Vector3 center, Vector3 centerB, float scale, Stroke[] strokes)
    {
        Vertex[] vertices = mesh.SkinSourceVertices!;
        uint[] indices = mesh.SkinSourceIndices!;
        Span<byte> pixels = _textures.Acquire(entity);
        const int size = BodyDamageTextures.Size;

        foreach (var stroke in strokes)
        {
            if (stroke.Amount <= 0f || stroke.Radius <= 0f || (uint)stroke.Channel > 2u) continue; // A (fluid type) goes with B
            bool fluid = stroke.Channel == BodyDamageTextures.ChannelFluid;
            if (fluid && stroke.Fluid == BodyDamageTextures.FluidNone) continue;
            float radius = stroke.Radius / scale; // mesh units

            // 1. Stamp: the strongest coverage of each texel over all triangles (max, so texels on the shared edge of two
            //    triangles are not counted twice).
            int sx0 = size, sy0 = size, sx1 = 0, sy1 = 0;
            Vector3 low = Vector3.Min(center, centerB) - new Vector3(radius);
            Vector3 high = Vector3.Max(center, centerB) + new Vector3(radius);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                if (t % BlockIndices == 0)
                {
                    var (min, max) = _bounds[t / BlockIndices];
                    if (max.X < low.X || max.Y < low.Y || max.Z < low.Z ||
                        min.X > high.X || min.Y > high.Y || min.Z > high.Z)
                    {
                        t += BlockIndices - 3;
                        continue;
                    }
                }
                uint ia = indices[t], ib = indices[t + 1], ic = indices[t + 2];
                if (ia >= vertices.Length || ib >= vertices.Length || ic >= vertices.Length) continue;
                Vector3 pa = _skinned[ia], pb = _skinned[ib], pc = _skinned[ic];

                // Every point of the triangle is within its longest edge of a corner.
                float longest = MathF.Sqrt(MathF.Max(Vector3.DistanceSquared(pa, pb), MathF.Max(Vector3.DistanceSquared(pb, pc), Vector3.DistanceSquared(pc, pa))));
                float nearestCorner = MathF.Sqrt(MathF.Min(SegmentDistanceSq(pa, center, centerB), MathF.Min(SegmentDistanceSq(pb, center, centerB), SegmentDistanceSq(pc, center, centerB))));
                if (nearestCorner > radius + longest) continue;

                RasterizeTriangle(vertices[ia].UV0 * size, vertices[ib].UV0 * size, vertices[ic].UV0 * size, pa, pb, pc,
                    center, centerB, radius, ref sx0, ref sy0, ref sx1, ref sy1);
            }
            if (sx0 >= sx1 || sy0 >= sy1) continue;

            // 2. Add the stamp into the channel and clear it for the next stroke. Fluid goes into the texels' fluid still to
            //    be added (B, A); the GPU adds it to what the skin already holds and sends back what doesn't fit.
            float spilled = 0f;
            for (int y = sy0; y < sy1; y++)
            {
                for (int x = sx0; x < sx1; x++)
                {
                    int i = y * size + x;
                    float f = _stamp[i];
                    if (f <= 0f) continue;
                    _stamp[i] = 0f;
                    float noise = 0.7f + 0.3f * Hash(x, y, stroke.Channel);
                    int baseIdx = i * 4;
                    int p = baseIdx + stroke.Channel;
                    float add = stroke.Amount * f * noise * 255f;
                    if (!fluid)
                    {
                        pixels[p] = (byte)Math.Min(255f, pixels[p] + add);
                        // Explicit bottom-layer coating ID (Mud/Dirt/Snow/Ash) packs into high nibble of A;
                        // legacy ChannelDirt (FluidNone) leaves high nibble 0 so A stays pure topID!
                        if (stroke.Channel == BodyDamageTextures.ChannelDirt && stroke.Fluid != BodyDamageTextures.FluidNone)
                        {
                            byte curA = pixels[baseIdx + BodyDamageTextures.ChannelFluidType];
                            pixels[baseIdx + BodyDamageTextures.ChannelFluidType] = BodyDamageTextures.PackTypes(BodyDamageTextures.TopType(curA), stroke.Fluid);
                        }
                        continue;
                    }

                    int have = pixels[p];
                    int put = Math.Min(255 - have, (int)(add + 0.5f));
                    spilled += add - put;
                    if (put <= 0) continue;
                    byte curTypes = pixels[baseIdx + BodyDamageTextures.ChannelFluidType];
                    byte topType = BodyDamageTextures.TopType(curTypes);
                    byte botType = BodyDamageTextures.BottomType(curTypes);
                    if (have == 0 || topType == stroke.Fluid || put >= have) topType = stroke.Fluid;
                    pixels[p] = (byte)(have + put);
                    pixels[baseIdx + BodyDamageTextures.ChannelFluidType] = BodyDamageTextures.PackTypes(topType, botType);
                }
            }
            _textures.MarkDirty(entity, sx0, sy0, sx1, sy1);
            if (fluid)
            {
                _fluidPaintedAt[entity] = (center + centerB) * 0.5f;
                if (spilled >= 1f) Spill(entity, (center + centerB) * 0.5f, stroke.Fluid, spilled);
            }
        }
    }

    /// <summary>
    /// Writes into <see cref="_stamp"/> the falloff of every texel covered by the UV triangle (a, b, c), plus up to
    /// 0.75 texel outside its edges so filtering doesn't pull unpainted texels in along UV seams.
    /// </summary>
    private void RasterizeTriangle(Vector2 a, Vector2 b, Vector2 c, Vector3 pa, Vector3 pb, Vector3 pc,
        Vector3 center, Vector3 centerB, float radius, ref int sx0, ref int sy0, ref int sx1, ref int sy1)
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

                float dSq = SegmentDistanceSq(surface, center, centerB);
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

    private static float SegmentDistanceSq(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float len = ab.LengthSquared();
        float t = len > 1e-12f ? Math.Clamp(Vector3.Dot(p - a, ab) / len, 0f, 1f) : 0f;
        return Vector3.DistanceSquared(p, a + ab * t);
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
