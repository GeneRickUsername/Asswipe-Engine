using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Armor;
using Asswipe.Client.Graphics.Weapons;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Renders hybrid clothing &amp; armor (<see cref="GarmentComponent"/>): procedurally generated body-hugging cloth
/// shells (shirts, pants), tensioned straps (bandoliers, harnesses), and rigid hard-surface pieces (revolved shells,
/// buckles, plates) mounted along straps or bones.
/// </summary>
public sealed partial class GarmentSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private MapBrushSystem _brushes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 105; // after SkinningPaletteSystem (100) so wearer bone palettes are fresh

    private static readonly QueryDescription Garments = new QueryDescription().WithAll<GarmentComponent, ArmorPieceComponent, TransformComponent>();

    private sealed class VisualSet
    {
        public Entity Wearer;
        public Entity SkinnedBodyEntity;
        public uint SkinnedBodyMeshId;
        public readonly List<Entity> SkinnedShells = new();
        public readonly List<(string Bone, Entity Visual)> FallbackShells = new();
        public readonly List<(Entity Visual, List<(float T, Entity Hard, Vector3 LocalPos, Quaternion LocalRot)> Mounted)> Straps = new();
        public readonly List<(GarmentHardPieceSpec Spec, Entity Visual)> Hard = new();
    }

    private readonly Dictionary<Entity, VisualSet> _visuals = new();
    private readonly Dictionary<string, uint> _shellMeshCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _strapMeshCache = new(StringComparer.Ordinal);
    private readonly List<Entity> _list = new();
    private readonly List<Entity> _stale = new();
    private readonly List<Entity> _subtreeScratch = new();

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (_visuals.Remove(ev.Entity, out var set)) DespawnSet(set);
    }

    public override void Update(float deltaTime)
    {
        _list.Clear();
        Core.World.Query(in Garments, (Entity e) => _list.Add(e));
        foreach (var e in _list)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var piece = e.Get<ArmorPieceComponent>();
            var garment = e.Get<GarmentComponent>();

            if (!SkeletonHierarchy.IsAlive(piece.Wearer))
            {
                if (_visuals.Remove(e, out var dropped)) DespawnSet(dropped);
                continue;
            }

            bool hasSet = _visuals.TryGetValue(e, out var set) && set.Wearer == piece.Wearer;
            // If we initially built fallback tubes before the wearer's skinned body mesh finished loading, upgrade once ready.
            if (hasSet && set!.SkinnedBodyMeshId == 0 && garment.Shells is { Count: > 0 } && TryFindWearerSkinnedBody(piece.Wearer, out _, out _, out _))
                hasSet = false;

            if (!hasSet)
            {
                if (set != null) DespawnSet(set);
                set = BuildVisuals(e, piece.Wearer, in garment);
                _visuals[e] = set;
            }

            SyncVisuals(piece.Wearer, in piece, set!);
        }

        _stale.Clear();
        foreach (var key in _visuals.Keys)
            if (!SkeletonHierarchy.IsAlive(key) || !key.Has<GarmentComponent>()) _stale.Add(key);
        foreach (var key in _stale)
        {
            DespawnSet(_visuals[key]);
            _visuals.Remove(key);
        }
    }

    private bool TryFindWearerSkinnedBody(Entity wearer, out Entity bodyEntity, out uint bodyMeshId, out Graphics.Vulkan.VulkanMeshAsset asset)
    {
        bodyEntity = Entity.Null;
        bodyMeshId = 0;
        asset = null!;
        _subtreeScratch.Clear();
        SkeletonHierarchy.CollectSubtree(wearer, _subtreeScratch, includeRoot: true, bonesOnly: false);
        foreach (var e in _subtreeScratch)
        {
            if (!e.IsAlive() || !e.Has<RenderMeshComponent>() || !e.Has<SkinnedMeshComponent>()) continue;
            uint meshId = e.Get<RenderMeshComponent>().MeshId;
            var candidate = _meshes.GetMesh(meshId);
            if (candidate?.SkinSourceVertices is { Length: > 0 } && candidate.SkinSourceIndices is { Length: >= 3 } && candidate.SkeletonData != null)
            {
                bodyEntity = e;
                bodyMeshId = meshId;
                asset = candidate;
                return true;
            }
        }
        return false;
    }

    private VisualSet BuildVisuals(Entity garmentEntity, Entity wearer, in GarmentComponent garment)
    {
        var set = new VisualSet { Wearer = wearer };
        float layerPad = garment.LayerOrder * 0.008f;
        var profile = wearer.Has<RagdollComponent>() && wearer.Get<RagdollComponent>().Profile.IsValid
            ? Proto.TryIndex<RagdollProfilePrototype>(wearer.Get<RagdollComponent>().Profile.Id!)
            : null;

        bool hasSkinnedBody = TryFindWearerSkinnedBody(wearer, out var bodyEntity, out uint bodyMeshId, out var bodyAsset);
        if (hasSkinnedBody)
        {
            set.SkinnedBodyEntity = bodyEntity;
            set.SkinnedBodyMeshId = bodyMeshId;
        }

        // 1. Procedural cloth shells: prefer extracting & inflating directly from the wearer's own skinned body mesh
        // so the cloth shares the wearer's exact skeletal deformation with zero joint seams; fall back to tubes if unskinned.
        if (garment.Shells != null)
        {
            foreach (var shell in garment.Shells)
            {
                bool builtSkinned = false;
                if (hasSkinnedBody && bodyAsset.SkeletonData != null)
                {
                    var boneIndices = ResolveBoneIndices(bodyAsset.SkeletonData, shell.Bones);
                    if (boneIndices.Count > 0)
                    {
                        var sorted = boneIndices.OrderBy(x => x).ToArray();
                        float inflation = shell.ThicknessM + layerPad;
                        string key = $"wearer_shell:{bodyMeshId}:{string.Join(",", sorted)}:{inflation:F3}:{shell.MaterialSlot}:{shell.Color.X:F2}:{shell.Color.Y:F2}:{shell.Color.Z:F2}";
                        if (!_shellMeshCache.TryGetValue(key, out uint meshId) || _meshes.GetMesh(meshId) == null)
                        {
                            var (verts, idx) = GarmentMeshGenerator.BuildFromWearerMesh(
                                bodyAsset.SkinSourceVertices!,
                                bodyAsset.SkinSourceIndices!,
                                boneIndices,
                                inflation,
                                shell.Color,
                                shell.MaterialSlot);
                            if (verts.Length > 0 && idx.Length >= 3)
                            {
                                meshId = _meshes.UploadDynamicMesh(verts, idx);
                                _meshes.GetMesh(meshId)?.AddRef();
                                _shellMeshCache[key] = meshId;
                            }
                            else
                            {
                                meshId = 0;
                            }
                        }
                        if (meshId != 0)
                        {
                            var bodySkin = bodyEntity.Get<SkinnedMeshComponent>();
                            var vis = Core.World.Create(
                                new TransformComponent { Position = default, Rotation = Quaternion.Identity, Scale = Vector3.One },
                                new RenderMeshComponent { MeshId = meshId },
                                new SkinnedMeshComponent { FinalBoneMatrices = bodySkin.FinalBoneMatrices, PaletteValid = bodySkin.PaletteValid }
                            );
                            set.SkinnedShells.Add(vis);
                            builtSkinned = true;
                        }
                    }
                }

                if (!builtSkinned)
                {
                    foreach (var boneName in shell.Bones)
                    {
                        var (rStart, rEnd, len) = DimensionsForBone(profile, boneName, shell.ThicknessM + layerPad);
                        string key = $"shell:{boneName}:{rStart:F3}:{rEnd:F3}:{len:F3}:{shell.Color.X:F2}:{shell.Color.Y:F2}:{shell.Color.Z:F2}";
                        if (!_shellMeshCache.TryGetValue(key, out uint meshId) || _meshes.GetMesh(meshId) == null)
                        {
                            var (verts, idx) = GarmentMeshGenerator.BuildClothSegment(rStart, rEnd, len, shell.Color, shell.MaterialSlot);
                            meshId = _meshes.UploadDynamicMesh(verts, idx);
                            _meshes.GetMesh(meshId)?.AddRef();
                            _shellMeshCache[key] = meshId;
                        }
                        var vis = SpawnVisual(meshId, Vector3.One);
                        set.FallbackShells.Add((boneName, vis));
                    }
                }
            }
        }

        // 2. Procedural tensioned straps (e.g., bandolier diagonal strap) + hard pieces arrayed along them
        if (garment.Straps != null)
        {
            foreach (var strap in garment.Straps)
            {
                if (strap.Anchors.Count < 2) continue;
                var pts = new List<Vector3>(strap.Anchors.Count);
                Vector3 center = Vector3.Zero;
                foreach (var a in strap.Anchors)
                {
                    Vector3 p = a.Offset * (1f + layerPad * 1.5f);
                    pts.Add(p);
                    center += p;
                }
                center /= pts.Count;

                string key = $"strap:{strap.Name}:{pts.Count}:{strap.WidthM:F3}:{strap.ThicknessM:F3}:{layerPad:F3}:{strap.Color.X:F2}:{strap.Color.Y:F2}";
                if (!_strapMeshCache.TryGetValue(key, out uint strapMeshId) || _meshes.GetMesh(strapMeshId) == null)
                {
                    var (verts, idx) = GarmentMeshGenerator.BuildStrapRibbon(pts, center, strap.WidthM, strap.ThicknessM, strap.ClosedLoop, strap.Color, strap.MaterialSlot);
                    strapMeshId = _meshes.UploadDynamicMesh(verts, idx);
                    _meshes.GetMesh(strapMeshId)?.AddRef();
                    _strapMeshCache[key] = strapMeshId;
                }
                var strapVis = SpawnVisual(strapMeshId, Vector3.One);
                var mounted = new List<(float T, Entity Hard, Vector3 LocalPos, Quaternion LocalRot)>();

                if (strap.MountedHard is { Count: > 0 } hardArr)
                {
                    uint hardMeshId = 0;
                    Vector3 hardScale = Vector3.One;
                    if (!string.IsNullOrEmpty(hardArr.AmmoId) && Proto.TryIndex<AmmoPrototype>(hardArr.AmmoId) is { } ammo)
                    {
                        hardMeshId = CartridgeMeshGenerator.GetOrBuild(_meshes, ammo, 12).LiveMeshId;
                        hardScale = new Vector3(1.15f); // slightly legible at third-person distance
                    }
                    else
                    {
                        hardMeshId = _brushes.CubeMesh(hardArr.Color);
                        hardScale = hardArr.Size;
                    }
                    if (hardMeshId != 0)
                    {
                        for (int i = 0; i < hardArr.Count; i++)
                        {
                            float frac = hardArr.Count == 1 ? 0.5f : i / (float)(hardArr.Count - 1);
                            float t = float.Lerp(hardArr.StartT, hardArr.EndT, frac);
                            var frame = GarmentMeshGenerator.SampleStrap(pts, center, strap.ClosedLoop, t);
                            Vector3 localPos = frame.Position + frame.Normal * hardArr.OutwardOffset;
                            // Orient cartridges perpendicular across the strap width (aligned with Binormal)
                            Quaternion localRot = BasisRotation(frame.Tangent, frame.Normal, frame.Binormal);
                            var hardVis = SpawnVisual(hardMeshId, hardScale);
                            mounted.Add((t, hardVis, localPos, localRot));
                        }
                    }
                }
                set.Straps.Add((strapVis, mounted));
            }
        }

        // 3. Standalone rigid hard pieces (buckles, badges, plates — supports Blender-sculpted .glb via MeshPath)
        if (garment.HardPieces != null)
        {
            foreach (var hp in garment.HardPieces)
            {
                uint meshId = !string.IsNullOrEmpty(hp.MeshPath)
                    ? _meshes.GetOrLoadMesh(hp.MeshPath)
                    : _brushes.CubeMesh(hp.Color);
                if (meshId == 0) continue;
                Vector3 scale = !string.IsNullOrEmpty(hp.MeshPath) ? Vector3.One : hp.Size;
                var vis = SpawnVisual(meshId, scale);
                set.Hard.Add((hp, vis));
            }
        }
        return set;
    }

    private static void SyncVisuals(Entity wearer, in ArmorPieceComponent piece, VisualSet set)
    {
        // 1a. GPU-skinned cloth shells extracted from the wearer's own mesh: mirror the body entity's transform & bone palette.
        if (set.SkinnedShells.Count > 0 && SkeletonHierarchy.IsAlive(set.SkinnedBodyEntity)
            && set.SkinnedBodyEntity.Has<TransformComponent>() && set.SkinnedBodyEntity.Has<SkinnedMeshComponent>())
        {
            var bodyTx = set.SkinnedBodyEntity.Get<TransformComponent>();
            var bodySkin = set.SkinnedBodyEntity.Get<SkinnedMeshComponent>();
            var bodyWorld = SkeletonHierarchy.ComputeWorldMatrix(set.SkinnedBodyEntity);
            foreach (var vis in set.SkinnedShells)
            {
                if (!SkeletonHierarchy.IsAlive(vis)) continue;
                ref var t = ref vis.Get<TransformComponent>();
                t.Position = bodyTx.Position;
                t.Rotation = bodyTx.Rotation;
                t.Scale = bodyTx.Scale;
                t.WorldMatrix = bodyWorld;
                ref var s = ref vis.Get<SkinnedMeshComponent>();
                s.FinalBoneMatrices = bodySkin.FinalBoneMatrices;
                s.PaletteValid = bodySkin.PaletteValid;
            }
        }

        if (set.FallbackShells.Count == 0 && set.Straps.Count == 0 && set.Hard.Count == 0) return;

        var bones = SkeletonHierarchy.BoneMap(wearer);

        foreach (var (boneName, vis) in set.FallbackShells)
        {
            if (!SkeletonHierarchy.IsAlive(vis) || !bones.TryGetValue(boneName, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
            ref var t = ref vis.Get<TransformComponent>();
            t.Position = world.GetTranslation();
            t.Rotation = BoneColliderMath.ExtractRotation(world);
            t.WorldMatrix = t.LocalMatrix;
        }

        string anchorBone = !string.IsNullOrEmpty(piece.WornBone) ? piece.WornBone : "chest";
        if (bones.TryGetValue(anchorBone, out var chest) && SkeletonHierarchy.IsAlive(chest))
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(chest);
            var chestPos = world.GetTranslation();
            var chestRot = BoneColliderMath.ExtractRotation(world);
            foreach (var (strapVis, mounted) in set.Straps)
            {
                if (SkeletonHierarchy.IsAlive(strapVis))
                {
                    ref var st = ref strapVis.Get<TransformComponent>();
                    st.Position = chestPos;
                    st.Rotation = chestRot;
                    st.WorldMatrix = st.LocalMatrix;
                }
                foreach (var (_, hardVis, localPos, localRot) in mounted)
                {
                    if (!SkeletonHierarchy.IsAlive(hardVis)) continue;
                    ref var ht = ref hardVis.Get<TransformComponent>();
                    ht.Position = chestPos + Vector3.Transform(localPos, chestRot).ToDouble();
                    ht.Rotation = Quaternion.Normalize(Quaternion.Concatenate(localRot, chestRot));
                    ht.WorldMatrix = ht.LocalMatrix;
                }
            }
        }

        float scabbardTilt = Asswipe.Client.Systems.Hands.DrawPhysics.ActiveScabbardTiltRad(wearer);
        foreach (var (spec, vis) in set.Hard)
        {
            if (!SkeletonHierarchy.IsAlive(vis) || !bones.TryGetValue(spec.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
            var pos = world.GetTranslation();
            var rot = BoneColliderMath.ExtractRotation(world);

            Vector3 localOffset = spec.Offset;
            Quaternion localRot = spec.Rotation;
            // Dynamically pivot belt scabbards around their belt hanger (locket at y=0, z=0.05) while drawing a blade.
            if (MathF.Abs(scabbardTilt) > 1e-4f && spec.Name.Contains("Scabbard", StringComparison.OrdinalIgnoreCase))
            {
                Vector3 hinge = new(spec.Offset.X, 0.0f, 0.05f);
                Quaternion tiltQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -scabbardTilt);
                localOffset = hinge + Vector3.Transform(spec.Offset - hinge, tiltQ);
                localRot = Quaternion.Normalize(Quaternion.Concatenate(tiltQ, spec.Rotation));
            }

            ref var ht = ref vis.Get<TransformComponent>();
            ht.Position = pos + Vector3.Transform(localOffset, rot).ToDouble();
            ht.Rotation = Quaternion.Normalize(Quaternion.Concatenate(localRot, rot));
            ht.WorldMatrix = ht.LocalMatrix;
        }
    }

    private static HashSet<uint> ResolveBoneIndices(AssimpSkeletonData skeleton, IReadOnlyList<string> boneNames)
    {
        var result = new HashSet<uint>();
        if (boneNames.Count == 0 || skeleton.BoneInfo.Count == 0) return result;
        foreach (var wanted in boneNames)
        {
            if (skeleton.BoneInfo.TryGetValue(wanted, out var exact))
            {
                result.Add(exact.Index);
                continue;
            }
            foreach (var (name, info) in skeleton.BoneInfo)
            {
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(info.Index);
                    break;
                }
            }
        }
        return result;
    }

    private Entity SpawnVisual(uint meshId, Vector3 scale) =>
        Core.World.Create(
            new TransformComponent { Position = default, Rotation = Quaternion.Identity, Scale = scale },
            new RenderMeshComponent { MeshId = meshId }
        );

    private void DespawnSet(VisualSet set)
    {
        foreach (var v in set.SkinnedShells) if (SkeletonHierarchy.IsAlive(v)) DespawnEntity(v);
        foreach (var (_, v) in set.FallbackShells) if (SkeletonHierarchy.IsAlive(v)) DespawnEntity(v);
        foreach (var (sv, mounted) in set.Straps)
        {
            if (SkeletonHierarchy.IsAlive(sv)) DespawnEntity(sv);
            foreach (var (_, hv, _, _) in mounted) if (SkeletonHierarchy.IsAlive(hv)) DespawnEntity(hv);
        }
        foreach (var (_, v) in set.Hard) if (SkeletonHierarchy.IsAlive(v)) DespawnEntity(v);
    }

    private static (float RStart, float REnd, float Length) DimensionsForBone(RagdollProfilePrototype? profile, string boneName, float pad)
    {
        if (profile?.Find(boneName) is { } col)
        {
            float r = MathF.Max(0.03f, col.Size.X) + pad;
            float len = MathF.Max(0.10f, col.Size.Y > 0.05f ? col.Size.Y : r * 2.1f);
            return (r * 0.96f, r * 1.04f, len);
        }
        return boneName switch
        {
            "chest" => (0.165f + pad, 0.185f + pad, 0.28f),
            "spine" => (0.150f + pad, 0.165f + pad, 0.20f),
            "hips" => (0.160f + pad, 0.155f + pad, 0.18f),
            "upper_arm.L" or "upper_arm.R" => (0.062f + pad, 0.072f + pad, 0.27f),
            "forearm.L" or "forearm.R" => (0.048f + pad, 0.058f + pad, 0.25f),
            "thigh.L" or "thigh.R" => (0.082f + pad, 0.098f + pad, 0.38f),
            "shin.L" or "shin.R" => (0.055f + pad, 0.074f + pad, 0.38f),
            _ => (0.08f + pad, 0.08f + pad, 0.20f)
        };
    }

    private static Quaternion BasisRotation(Vector3 xAxis, Vector3 yAxis, Vector3 zAxis)
    {
        var m = new Matrix4x4(
            xAxis.X, xAxis.Y, xAxis.Z, 0f,
            yAxis.X, yAxis.Y, yAxis.Z, 0f,
            zAxis.X, zAxis.Y, zAxis.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
