using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Cars;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Craft;

/// <summary>
/// Manages hollow craft interiors:
/// 1. Automatically binds interactive 1D Alt-drag <see cref="HatchComponent"/> lids onto every
///    <see cref="HullSectorKind.Hatch"/> face of a <see cref="HullCageComponent"/> with matching armor thickness,
///    pivot hinge axis, inside/outside climb points, and interior dogging lock wheel.
/// 2. Tracks real enclosed crew volume, airtightness, cabin pressure, and buoyancy in <see cref="CompartmentVolumeComponent"/>.
/// 3. Exposes climbable rim holds (<see cref="TryFindRimHold"/>) around open hatches, boat gunwales, and frame rails
///    so the reworked ipsilateral scramble/climbing system clambers smoothly into &amp; out of interiors.
/// </summary>
public sealed class CraftInteriorSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -69; // right before HatchSystem (-68)

    private static readonly QueryDescription HullQuery = new QueryDescription().WithAll<HullCageComponent, TransformComponent>();
    private static readonly QueryDescription FrameQuery = new QueryDescription().WithAll<FrameGraphComponent, TransformComponent>();
    private static readonly QueryDescription HatchLinkQuery = new QueryDescription().WithAll<CraftHatchLinkComponent, HatchComponent, TransformComponent>();

    /// <summary>When true (e.g. while Factory Floor editor is open), runtime interactive hatch lid entities are suppressed so preview hulls never leave stray plates on the hangar floor.</summary>
    public bool SuppressRuntimeHatches;

    private static readonly QueryDescription LidQuery = new QueryDescription().WithAll<HullLidComponent, HatchComponent>();
    private readonly Dictionary<Entity, int> _openLids = new();

    private readonly Dictionary<(Entity Hull, int Face), Entity> _boundHatches = new();
    private readonly List<Entity> _scratch = new();
    private readonly List<Entity> _staleHatches = new();

    public override void Update(float deltaTime)
    {
        // Prune dead hull/hatch bindings AND despawn any orphaned hatch lid entity whose parent hull died or became a non-colliding ghost!
        foreach (var kv in _boundHatches.ToList())
        {
            bool hullValid = kv.Key.Hull.IsAlive() && kv.Key.Hull.Has<HullCageComponent>() && kv.Key.Hull.Get<HullCageComponent>().Collide;
            bool hatchAlive = kv.Value.IsAlive();
            bool sectorStillHatch = false;
            if (hullValid)
            {
                ref var hc = ref kv.Key.Hull.Get<HullCageComponent>();
                var cage = CraftDesign.ResolveHull(ref hc);
                sectorStillHatch = cage != null && (uint)kv.Key.Face < (uint)cage.Faces.Count && cage.Faces[kv.Key.Face].Sector == HullSectorKind.Hatch;
            }
            if (!hullValid || !sectorStillHatch || SuppressRuntimeHatches || !hatchAlive)
            {
                if (hatchAlive) DespawnEntity(kv.Value);
                _boundHatches.Remove(kv.Key);
            }
        }

        // Sweep any stray CraftHatchLink entities not tracked in _boundHatches whose HullEntity is gone or suppressed
        _staleHatches.Clear();
        Core.World.Query(in HatchLinkQuery, (Entity hatchEnt, ref CraftHatchLinkComponent link) =>
        {
            if (SuppressRuntimeHatches || !link.HullEntity.IsAlive() || !link.HullEntity.Has<HullCageComponent>() || !link.HullEntity.Get<HullCageComponent>().Collide)
                _staleHatches.Add(hatchEnt);
        });
        for (int i = 0; i < _staleHatches.Count; i++)
            if (_staleHatches[i].IsAlive()) DespawnEntity(_staleHatches[i]);

        _openLids.Clear();
        Core.World.Query(in LidQuery, (Entity e, ref HullLidComponent lid, ref HatchComponent hatch) =>
        {
            if (lid.IntoHull && !HatchSystem.IsSealed(e)) _openLids[lid.Hull] = _openLids.GetValueOrDefault(lid.Hull) + 1;
        });

        _scratch.Clear();
        Core.World.Query(in HullQuery, (Entity e) => _scratch.Add(e));
        foreach (var hull in _scratch)
        {
            if (!hull.IsAlive() || !hull.Has<HullCageComponent>()) continue;
            ref var hc = ref hull.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage == null) continue;

            if (!SuppressRuntimeHatches && hc.Collide)
                EnsureSectorHatches(hull, cage);
            UpdateCompartment(hull, cage, deltaTime);
        }

        // Keep bound hatch entities locked to their parent hull transform (moves/rotates with the vehicle/turret!)
        Core.World.Query(in HatchLinkQuery, (Entity hatchEnt, ref CraftHatchLinkComponent link, ref HatchComponent hatch, ref TransformComponent ht) =>
        {
            if (!link.HullEntity.IsAlive() || !link.HullEntity.Has<TransformComponent>() || !link.HullEntity.Has<HullCageComponent>()) return;
            ref var hc = ref link.HullEntity.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage == null || (uint)link.FaceIndex >= (uint)cage.Faces.Count) return;

            var parentTf = link.HullEntity.Get<TransformComponent>();
            var parentRot = parentTf.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(parentTf.Rotation) : Quaternion.Identity;
            var parentScale = parentTf.Scale == default ? Vector3.One : parentTf.Scale;

            ComputeFaceFrame(cage, link.FaceIndex, out Vector3 center, out Vector3 normal, out Vector3 tangent, out float width, out float length);
            Vector3 worldOffset = Vector3.Transform(center * parentScale, parentRot);
            ht.Position = parentTf.Position + worldOffset.ToDouble();
            ht.Rotation = Quaternion.Normalize(parentRot * BuildFaceOrientation(normal, tangent));
            ht.Scale = Vector3.One;
            ht.WorldMatrix = ht.LocalMatrix;

            link.ApertureWidth = width * MathF.Abs(parentScale.X);
            link.ApertureLength = length * MathF.Abs(parentScale.Z);
            hatch.LidSize = new Vector3(Math.Clamp(link.ApertureWidth, 0.45f, 2.5f), Math.Clamp(cage.Faces[link.FaceIndex].ThicknessMm * 0.001f, 0.03f, 0.16f), Math.Clamp(link.ApertureLength, 0.45f, 2.5f));
            hatch.LidPivot = new Vector3(0f, 0f, -hatch.LidSize.Z * 0.5f);
            hatch.ArmorThicknessMm = cage.Faces[link.FaceIndex].ThicknessMm;
        });
    }

    private void EnsureSectorHatches(Entity hull, HullCage cage)
    {
        var parentTf = hull.Get<TransformComponent>();
        var parentRot = parentTf.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(parentTf.Rotation) : Quaternion.Identity;
        var parentScale = parentTf.Scale == default ? Vector3.One : parentTf.Scale;

        for (int fi = 0; fi < cage.Faces.Count; fi++)
        {
            if (cage.Faces[fi].Sector != HullSectorKind.Hatch) continue;
            var key = (hull, fi);
            if (_boundHatches.TryGetValue(key, out var existing) && existing.IsAlive()) continue;

            ComputeFaceFrame(cage, fi, out Vector3 center, out Vector3 normal, out Vector3 tangent, out float width, out float length);
            float w = Math.Clamp(width * MathF.Abs(parentScale.X), 0.50f, 2.4f);
            float l = Math.Clamp(length * MathF.Abs(parentScale.Z), 0.50f, 2.4f);
            float thick = Math.Clamp(cage.Faces[fi].ThicknessMm * 0.001f, 0.035f, 0.16f);

            var hatchEnt = SpawnEntity();
            AddComponent(hatchEnt, new TransformComponent
            {
                Position = parentTf.Position + Vector3.Transform(center * parentScale, parentRot).ToDouble(),
                Rotation = Quaternion.Normalize(parentRot * BuildFaceOrientation(normal, tangent)),
                Scale = Vector3.One
            });
            AddComponent(hatchEnt, new HatchComponent
            {
                LidPivot = new Vector3(0f, 0f, -l * 0.5f),
                HingeAxis = Vector3.UnitX,
                OpenAngleDeg = 108f,
                OutsidePoint = new Vector3(0f, 0.85f, 0f),
                InsidePoint = new Vector3(0f, -0.85f, 0f),
                TurnedOutPoint = new Vector3(0f, 0.45f, 0f),
                ArmorThicknessMm = cage.Faces[fi].ThicknessMm,
                SealsAir = true,
                SupportsTurnedOut = true,
                HasLockWheel = true,
                LidSize = new Vector3(w, thick, l),
                Tag = $"HullHatch_{fi}"
            });
            AddComponent(hatchEnt, new CraftHatchLinkComponent
            {
                HullEntity = hull,
                FaceIndex = fi,
                ApertureWidth = w,
                ApertureLength = l
            });
            _boundHatches[key] = hatchEnt;
        }
    }

    private void UpdateCompartment(Entity hull, HullCage cage, float dt)
    {
        if (!hull.Has<CompartmentVolumeComponent>())
            AddComponent(hull, new CompartmentVolumeComponent());

        ref var comp = ref hull.Get<CompartmentVolumeComponent>();
        if (comp.LastHullRevision != cage.Revision)
        {
            comp.LastHullRevision = cage.Revision;
            var scale = hull.Has<TransformComponent>() && hull.Get<TransformComponent>().Scale != default
                ? Vector3.Abs(hull.Get<TransformComponent>().Scale)
                : Vector3.One;
            float volScale = scale.X * scale.Y * scale.Z;
            comp.EnclosedVolumeM3 = MathF.Max(0f, cage.ComputeEnclosedVolume() * volScale);
            comp.BuoyancyVolumeM3 = comp.EnclosedVolumeM3;
        }

        int openCount = _openLids.GetValueOrDefault(hull) + (cage.Stamps.Count > 0 ? HullCageMesher.SharedMesh(cage).OpenHoles : 0);
        for (int fi = 0; fi < cage.Faces.Count; fi++)
        {
            var sector = cage.Faces[fi].Sector;
            if (sector == HullSectorKind.Open)
            {
                openCount++;
            }
            else if (sector == HullSectorKind.Hatch)
            {
                if (_boundHatches.TryGetValue((hull, fi), out var hatchEnt) && hatchEnt.IsAlive() && hatchEnt.Has<HatchComponent>())
                {
                    if (!HatchSystem.IsSealed(hatchEnt))
                        openCount++;
                }
                else
                {
                    openCount++;
                }
            }
        }

        comp.OpenApertureCount = openCount;
        comp.IsAirtight = comp.EnclosedVolumeM3 > 0.25f && openCount == 0;

        if (!comp.IsAirtight && dt > 0f)
        {
            // Slowly equalize cabin pressure if an aperture is open
            comp.PressureKpa = MathF.Max(0f, comp.PressureKpa - (openCount * 12f) * dt);
        }
        else if (comp.IsAirtight && dt > 0f && comp.PressureKpa < 101.3f)
        {
            // Sealed cabin repressurizes cleanly once hatches are dogged shut
            comp.PressureKpa = MathF.Min(101.3f, comp.PressureKpa + 8f * dt);
        }
    }

    /// <summary>
    /// Searches nearby open hatch coaming rims, open boat gunwales, and continuous <see cref="FrameGraph"/> rails
    /// for a climbable hand/foot hold near <paramref name="worldPoint"/> (used by ipsilateral climbing/scrambling).
    /// </summary>
    public static bool TryFindRimHold(Arch.Core.World world, Vector3D<double> worldPoint, float searchRadius, out Vector3D<double> holdWorld, out Vector3 holdNormal)
    {
        var bestHold = worldPoint;
        var bestNormal = Vector3.UnitY;
        double bestDistSq = searchRadius * searchRadius;
        bool found = false;

        world.Query(in HullQuery, (Entity e, ref HullCageComponent hc, ref TransformComponent t) =>
        {
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage == null) return;
            var rot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            var mesh = HullCageMesher.SharedMesh(cage);
            for (int i = 0; i < mesh.RimEdges.Count; i++)
            {
                var rim = mesh.RimEdges[i];
                var a = t.Position + Vector3.Transform(rim.A * scl, rot).ToDouble();
                var b = t.Position + Vector3.Transform(rim.B * scl, rot).ToDouble();
                var closest = ClosestPointOnSegment(worldPoint, a, b);
                double dSq = (closest - worldPoint).LengthSquared;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestHold = closest;
                    bestNormal = Vector3.Normalize(Vector3.Transform(rim.OutwardNormal, rot));
                    found = true;
                }
            }
        });

        world.Query(in FrameQuery, (Entity e, ref FrameGraphComponent fg, ref TransformComponent t) =>
        {
            var graph = CraftDesign.ResolveFrame(ref fg);
            if (graph == null) return;
            var rot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            var scl = t.Scale == default ? Vector3.One : t.Scale;
            for (int i = 0; i < graph.Beams.Count; i++)
            {
                var beam = graph.Beams[i];
                if (!beam.Climbable || (uint)beam.NodeA >= (uint)graph.Nodes.Count || (uint)beam.NodeB >= (uint)graph.Nodes.Count) continue;
                var a = t.Position + Vector3.Transform(graph.Nodes[beam.NodeA].Position * scl, rot).ToDouble();
                var b = t.Position + Vector3.Transform(graph.Nodes[beam.NodeB].Position * scl, rot).ToDouble();
                var closest = ClosestPointOnSegment(worldPoint, a, b);
                double dSq = (closest - worldPoint).LengthSquared;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestHold = closest;
                    var diff = (worldPoint - closest).ToFloat();
                    bestNormal = diff.LengthSquared() > 1e-6f ? Vector3.Normalize(diff) : Vector3.UnitY;
                    found = true;
                }
            }
        });

        holdWorld = bestHold;
        holdNormal = bestNormal;
        return found;
    }

    public static void ComputeFaceFrame(HullCage cage, int faceIndex, out Vector3 center, out Vector3 normal, out Vector3 tangent, out float width, out float length)
    {
        var f = cage.Faces[faceIndex];
        center = Vector3.Zero;
        int n = f.Vertices.Length;
        for (int i = 0; i < n; i++) center += cage.Vertices[f.Vertices[i]].Position;
        if (n > 0) center /= n;

        Vector3 a = cage.Vertices[f.Vertices[0]].Position;
        Vector3 b = cage.Vertices[f.Vertices[1 % n]].Position;
        Vector3 c = cage.Vertices[f.Vertices[2 % n]].Position;
        normal = Vector3.Cross(b - a, c - a);
        normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
        tangent = (b - a).LengthSquared() > 1e-8f ? Vector3.Normalize(b - a) : Vector3.UnitX;
        Vector3 bitangent = Vector3.Normalize(Vector3.Cross(normal, tangent));

        float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            Vector3 rel = cage.Vertices[f.Vertices[i]].Position - center;
            float u = Vector3.Dot(rel, tangent);
            float v = Vector3.Dot(rel, bitangent);
            minU = MathF.Min(minU, u); maxU = MathF.Max(maxU, u);
            minV = MathF.Min(minV, v); maxV = MathF.Max(maxV, v);
        }
        width = MathF.Max(0.4f, maxU - minU);
        length = MathF.Max(0.4f, maxV - minV);
    }

    internal static Quaternion BuildFaceOrientation(Vector3 normal, Vector3 tangent)
    {
        Vector3 up = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
        Vector3 right = tangent - up * Vector3.Dot(tangent, up);
        right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
        Vector3 fwd = Vector3.Normalize(Vector3.Cross(right, up));
        var m = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            fwd.X, fwd.Y, fwd.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    private static Vector3D<double> ClosestPointOnSegment(Vector3D<double> p, Vector3D<double> a, Vector3D<double> b)
    {
        var ab = b - a;
        double lenSq = ab.LengthSquared;
        if (lenSq < 1e-9) return a;
        double t = Math.Clamp(Vector3D.Dot(p - a, ab) / lenSq, 0.0, 1.0);
        return a + ab * t;
    }
}
