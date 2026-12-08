using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>One armor panel a ray crosses: the piece, the panel, how far along the ray and the face it enters through.</summary>
public readonly record struct ArmorPanelHit(Entity Piece, int Panel, ArmorPanelDefinition Definition, float Distance, Vector3 Normal);

/// <summary>
/// Armor pieces as objects (<see cref="ArmorPieceComponent"/>): equips them on characters, keeps each piece on its
/// wearer's bone (or where it lies), draws its panels as boxes, and traces rays through them for DamageSystem.
/// PostPhysics / 41: after IK (0) and the held weapons (40), so pieces sit on this frame's solved bones.
/// </summary>
public sealed class ArmorPieceSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 41;

    /// <summary>Panels are drawn at least this thick (m) so thin plates stay visible.</summary>
    public const float MinVisualThickness = 0.006f;

    private readonly QueryDescription _pieces = new QueryDescription().WithAll<ArmorPieceComponent, TransformComponent>();
    private readonly List<Entity> _list = new();
    private readonly Dictionary<Entity, (string Key, List<Entity> Parts)> _visuals = new();
    private readonly List<Entity> _stale = new();
    private readonly Dictionary<Entity, Dictionary<string, Entity>> _boneMaps = new();

    public override void Update(float deltaTime)
    {
        _list.Clear();
        Core.World.Query(in _pieces, (Entity e) => _list.Add(e));
        foreach (var piece in _list)
        {
            if (!SkeletonHierarchy.IsAlive(piece)) continue;
            ref var p = ref piece.Get<ArmorPieceComponent>();
            if (p.Wearer != Entity.Null && !SkeletonHierarchy.IsAlive(p.Wearer)) p.Wearer = Entity.Null;
            if (p.Wearer != Entity.Null && TryWornPose(in p, out var pos, out var rot))
            {
                ref var t = ref piece.Get<TransformComponent>();
                t.Position = pos;
                t.Rotation = rot;
                t.Scale = Asswipe.Shared.Components.Inventory.ArmorSocket.SafeScaleOf(p.WornScale);
                t.WorldMatrix = t.LocalMatrix;
            }
            Draw(piece, in p);
        }

        _stale.Clear();
        foreach (var key in _visuals.Keys)
            if (!SkeletonHierarchy.IsAlive(key) || !key.Has<ArmorPieceComponent>()) _stale.Add(key);
        foreach (var key in _stale)
        {
            foreach (var part in _visuals[key].Parts) if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
            _visuals.Remove(key);
        }
        if (_boneMaps.Count > 256) _boneMaps.Clear();
    }

    // =========================================================================================================
    // Equip
    // =========================================================================================================

    /// <summary>
    /// Spawns armor piece <paramref name="pieceId"/> and puts it on <paramref name="wearer"/>: on <paramref name="bone"/> at
    /// <paramref name="offset"/> / <paramref name="rotation"/> (bone frame) when given, else at the piece's own fit.
    /// Returns the piece entity (Null if the prototype has no ArmorPiece component).
    /// </summary>
    public Entity Equip(Entity wearer, string pieceId, string? bone = null, Vector3? offset = null, Quaternion? rotation = null, Vector3? scale = null)
    {
        var proto = Proto.TryGetEntityPrototype(pieceId);
        if (proto == null || !proto.Components.Keys.Any(k => string.Equals(k, "ArmorPiece", StringComparison.OrdinalIgnoreCase)))
        {
            LogError($"'{pieceId}' is not an armor piece (no ArmorPiece component).");
            return Entity.Null;
        }
        var piece = Proto.SpawnFromPrototype(pieceId);
        if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ArmorPieceComponent>()) return Entity.Null;
        if (string.IsNullOrEmpty(piece.Get<ArmorPieceComponent>().Name)) piece.Get<ArmorPieceComponent>().Name = pieceId;
        if (!piece.Has<TransformComponent>()) AddComponent(piece, new TransformComponent { Scale = Vector3.One });
        Wear(wearer, piece, bone, offset, rotation, scale);
        return piece;
    }

    /// <summary>
    /// Puts an existing piece entity on <paramref name="wearer"/> (see <see cref="Equip"/>), at <paramref name="scale"/>
    /// (a socket's scale; 1 when not given).
    /// </summary>
    public void Wear(Entity wearer, Entity piece, string? bone = null, Vector3? offset = null, Quaternion? rotation = null, Vector3? scale = null)
    {
        ref var p = ref piece.Get<ArmorPieceComponent>();
        if (string.IsNullOrEmpty(p.Name)) p.Name = "Armor";
        p.Wearer = wearer;
        p.WornBone = bone ?? p.Bone;
        p.WornOffset = offset ?? p.Offset;
        p.WornRotation = rotation ?? (p.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(p.Rotation) : Quaternion.Identity);
        p.WornScale = Asswipe.Shared.Components.Inventory.ArmorSocket.SafeScaleOf(scale ?? Vector3.One);
        p.Integrity ??= Enumerable.Repeat(1f, p.Panels.Count).ToArray();
        if (!wearer.Has<WornArmorComponent>()) AddComponent(wearer, new WornArmorComponent());
        ref var worn = ref wearer.Get<WornArmorComponent>();
        worn.Pieces ??= new List<Entity>();
        if (!worn.Pieces.Contains(piece)) worn.Pieces.Add(piece);
    }

    /// <summary>Takes a piece off (it stays where it was, as an object). Returns false if it was not worn.</summary>
    public bool Unequip(Entity piece)
    {
        if (!SkeletonHierarchy.IsAlive(piece) || !piece.Has<ArmorPieceComponent>()) return false;
        ref var p = ref piece.Get<ArmorPieceComponent>();
        var wearer = p.Wearer;
        p.Wearer = Entity.Null;
        p.WornScale = Vector3.One;
        if (piece.Has<TransformComponent>()) piece.Get<TransformComponent>().Scale = Vector3.One;
        if (SkeletonHierarchy.IsAlive(wearer) && wearer.Has<WornArmorComponent>()) wearer.Get<WornArmorComponent>().Pieces?.Remove(piece);
        return wearer != Entity.Null;
    }

    /// <summary>Unequips and despawns every piece <paramref name="wearer"/> wears.</summary>
    public void StripAll(Entity wearer)
    {
        if (!SkeletonHierarchy.IsAlive(wearer) || !wearer.Has<WornArmorComponent>()) return;
        var pieces = wearer.Get<WornArmorComponent>().Pieces;
        if (pieces == null) return;
        foreach (var piece in pieces.ToList())
        {
            Unequip(piece);
            if (SkeletonHierarchy.IsAlive(piece)) DespawnEntity(piece);
        }
        pieces.Clear();
    }

    /// <summary>Pieces <paramref name="wearer"/> wears (alive ones).</summary>
    public IEnumerable<Entity> Worn(Entity wearer) =>
        SkeletonHierarchy.IsAlive(wearer) && wearer.Has<WornArmorComponent>() && wearer.Get<WornArmorComponent>().Pieces is { } list
            ? list.Where(SkeletonHierarchy.IsAlive) : Enumerable.Empty<Entity>();

    // =========================================================================================================
    // Pose
    // =========================================================================================================

    private bool TryBone(Entity rig, string name, out Entity bone)
    {
        bone = Entity.Null;
        if (string.IsNullOrEmpty(name)) return false;
        if (!_boneMaps.TryGetValue(rig, out var map) || !map.TryGetValue(name, out bone) || !SkeletonHierarchy.IsAlive(bone))
        {
            map = new Dictionary<string, Entity>(StringComparer.Ordinal);
            SkeletonHierarchy.BuildBoneNameMap(rig, map);
            _boneMaps[rig] = map;
            if (!map.TryGetValue(name, out bone)) return false;
        }
        return SkeletonHierarchy.IsAlive(bone);
    }

    /// <summary>World transform a worn piece should have: its bone's (or the wearer's) transform times its fit.</summary>
    public bool TryWornPose(in ArmorPieceComponent p, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!SkeletonHierarchy.IsAlive(p.Wearer)) return false;
        Matrix4X4<double> basis = TryBone(p.Wearer, p.WornBone, out var bone)
            ? SkeletonHierarchy.ComputeWorldMatrix(bone)
            : SkeletonHierarchy.ComputeWorldMatrix(p.Wearer);
        Quaternion baseRot = BoneColliderMath.ExtractRotation(basis);
        Quaternion fit = p.WornRotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(p.WornRotation) : Quaternion.Identity;
        position = basis.GetTranslation() + Vector3.Transform(p.WornOffset, baseRot).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(fit, baseRot));
        return true;
    }

    /// <summary>A panel's world centre and rotation for a piece at <paramref name="piecePos"/> / <paramref name="pieceRot"/> (scale 1).</summary>
    public static void PanelWorld(ArmorPanelDefinition panel, Vector3D<double> piecePos, Quaternion pieceRot, out Vector3D<double> centre, out Quaternion rotation)
    {
        centre = piecePos + Vector3.Transform(panel.Position, pieceRot).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(panel.SafeRotation, pieceRot));
    }

    /// <summary>
    /// A panel's world centre, rotation and size for a piece scaled by <paramref name="pieceScale"/> (its socket's scale,
    /// per axis of the piece frame). The panel's centre is scaled like a point; its width and height axes are scaled as
    /// vectors, so a uniform scale keeps its shape and slope, and a non-uniform one stretches it the way the piece's model
    /// stretches (the panel stays a flat rectangle: its axes are re-squared). Thickness is the layers', never scaled.
    /// </summary>
    public static void PanelWorld(ArmorPanelDefinition panel, Vector3D<double> piecePos, Quaternion pieceRot, Vector3 pieceScale,
        out Vector3D<double> centre, out Quaternion rotation, out Vector2 size)
    {
        Vector3 s = Asswipe.Shared.Components.Inventory.ArmorSocket.SafeScaleOf(pieceScale);
        Quaternion local = panel.SafeRotation;
        size = new Vector2(MathF.Abs(panel.Size.X), MathF.Abs(panel.Size.Y));
        if (Vector3.Distance(s, Vector3.One) > 1e-5f)
        {
            Vector3 u = Vector3.Transform(Vector3.UnitX, local) * s;
            Vector3 v = Vector3.Transform(Vector3.UnitY, local) * s;
            float su = u.Length(), sv = v.Length();
            Vector3 x = u / su;
            Vector3 y = v - x * Vector3.Dot(v, x);
            y = y.LengthSquared() > 1e-10f ? Vector3.Normalize(y) : Vector3.Normalize(Vector3.Cross(Vector3.Transform(Vector3.UnitZ, local), x));
            Vector3 z = Vector3.Cross(x, y);
            local = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
            size *= new Vector2(su, sv);
        }
        centre = piecePos + Vector3.Transform(panel.Position * s, pieceRot).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(local, pieceRot));
    }

    /// <summary>A piece transform's scale (its socket's), 1 when unset.</summary>
    public static Vector3 PieceScale(in TransformComponent t) => Asswipe.Shared.Components.Inventory.ArmorSocket.SafeScaleOf(t.Scale);

    private void Draw(Entity piece, in ArmorPieceComponent p)
    {
        string key = p.Panels.Count + "#" + string.Join(",", p.Panels.Select(x => x.Color.GetHashCode()));
        if (!_visuals.TryGetValue(piece, out var vis) || vis.Key != key)
        {
            if (vis.Parts != null) foreach (var old in vis.Parts) if (SkeletonHierarchy.IsAlive(old)) DespawnEntity(old);
            var parts = new List<Entity>(p.Panels.Count);
            foreach (var panel in p.Panels)
            {
                var ent = SpawnEntity();
                AddComponent(ent, new TransformComponent { Scale = Vector3.Zero });
                uint mesh = _brushes.CubeMesh(panel.Color);
                if (mesh != 0) AddComponent(ent, new RenderMeshComponent { MeshId = mesh });
                parts.Add(ent);
            }
            _visuals[piece] = vis = (key, parts);
        }

        ref var pt = ref piece.Get<TransformComponent>();
        Quaternion pieceRot = pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity;
        bool hidden = p.HidePanelBoxes || HasModel(piece);
        for (int i = 0; i < p.Panels.Count && i < vis.Parts.Count; i++)
        {
            var part = vis.Parts[i];
            if (!SkeletonHierarchy.IsAlive(part)) continue;
            var panel = p.Panels[i];
            bool destroyed = hidden || p.Integrity != null && i < p.Integrity.Length && p.Integrity[i] <= 0f;
            PanelWorld(panel, pt.Position, pieceRot, PieceScale(in pt), out var centre, out var rot, out var size);
            ref var t = ref part.Get<TransformComponent>();
            t.Position = centre;
            t.Rotation = rot;
            t.Scale = destroyed ? Vector3.Zero : new Vector3(size.X, size.Y, MathF.Max(MinVisualThickness, panel.ThicknessM));
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    /// <summary>True when the piece entity has a model of its own (then its panels are not drawn as boxes).</summary>
    public static bool HasModel(Entity piece) => piece.Has<LoadMeshComponent>() || piece.Has<RenderMeshComponent>();

    // =========================================================================================================
    // Ray tracing (DamageSystem, Armor Editor)
    // =========================================================================================================

    /// <summary>
    /// Every intact panel of the pieces <paramref name="wearer"/> wears that the ray from <paramref name="origin"/> along
    /// <paramref name="direction"/> enters within <paramref name="maxDistance"/>, nearest (outermost) first.
    /// </summary>
    public void CollectPanels(Entity wearer, Vector3D<double> origin, Vector3 direction, float maxDistance, List<ArmorPanelHit> into)
    {
        into.Clear();
        foreach (var piece in Worn(wearer)) AddPanels(piece, origin, direction, maxDistance, into);
        into.Sort((a, b) => a.Distance.CompareTo(b.Distance));
    }

    /// <summary>Panels of one piece (worn or not) the ray enters.</summary>
    public void AddPanels(Entity piece, Vector3D<double> origin, Vector3 direction, float maxDistance, List<ArmorPanelHit> into)
    {
        if (!piece.Has<ArmorPieceComponent>() || !piece.Has<TransformComponent>() || direction.LengthSquared() < 1e-12f) return;
        Vector3 dir = Vector3.Normalize(direction);
        ref var p = ref piece.Get<ArmorPieceComponent>();
        ref var pt = ref piece.Get<TransformComponent>();
        Quaternion pieceRot = pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity;
        for (int i = 0; i < p.Panels.Count; i++)
        {
            if (p.Integrity != null && i < p.Integrity.Length && p.Integrity[i] <= 0f) continue;
            var panel = p.Panels[i];
            PanelWorld(panel, pt.Position, pieceRot, PieceScale(in pt), out var centre, out var rot, out var size);
            Vector3 half = new(size.X * 0.5f, size.Y * 0.5f, panel.ThicknessM * 0.5f);
            // Relative to the ray origin, in float, so far-away worlds keep their precision.
            if (!MapMath.RayBox(Vector3.Zero, dir, (centre - origin).ToFloat(), rot, half, maxDistance, out float d, out _)) continue;
            // The plate's broad face sets the obliquity, whichever box face the ray formally enters by: a grazing shot
            // clipping a thin plate's edge is a near-90 deg hit on the plate, not a square hit on its edge.
            Vector3 face = Vector3.Transform(Vector3.UnitZ, rot);
            into.Add(new ArmorPanelHit(piece, i, panel, d, Vector3.Dot(face, dir) <= 0f ? face : -face));
        }
    }
}
