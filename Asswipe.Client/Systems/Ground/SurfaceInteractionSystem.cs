using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Collects 3D analytic capsule/sphere primitives (character feet, knees/hips/torso when low/crawling, and nearby
/// dynamic physics bodies/wheels) and stages active CubeSphere spatial-hash tiles for <see cref="SurfaceInteractionPass"/>.
/// Respects true 3D clearance so standing legs, floating chassis, and bridges never stamp fake footprints underneath.
/// </summary>
public sealed class SurfaceInteractionSystem : EntitySystem
{
    private const double GatherRadius = 48.0;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SurfaceInteractionPass _pass = default!;

    private static readonly QueryDescription CharactersQuery = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<SurfaceInteractionPass.GpuInteractionPrimitive> _prims = new(128);
    private readonly List<(Vector3D<double> Center, float Radius)> _primBounds = new(128);
    private readonly Dictionary<SurfaceInteractionPass.TileKey, List<int>> _touchedTiles = new(32);
    private readonly Dictionary<Entity, Vector3D<double>> _prevCharPos = new(64);
    private readonly HashSet<SurfaceInteractionPass.TileKey> _activeDecaySet = new(64);

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs before GrassPass and VulkanRenderSystem.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0.001f, 0.05f);
        _pass.BeginStage(dt);

        var eye = RenderFrameContext.Eye;
        int camSlot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(eye);
        if (_ground.Nearest(eye, out var frame) is var planet && planet == Entity.Null) return;
        if (_spaces.SlotOf(planet) != camSlot) return;

        var settings = planet.Get<PlanetComponent>();
        var ground = _ground.Soon(settings);
        if (ground == null) return;

        var eyeInPlanet = frame.In(eye);
        if (eyeInPlanet.Length < 1.0) return;
        if (eyeInPlanet.Length - ground.Radius > ground.Highest + GatherRadius + 25.0) return;

        uint tilesPerSide = SurfaceInteractionPass.TilesPerSideFor(ground);
        uint planetHash = SurfaceInteractionPass.PlanetHashOf(settings.Seed);
        double tileWidth = ground.Radius * (Math.PI * 0.5) / tilesPerSide;
        float elasticDecay = MathF.Exp(-dt * 0.22f);

        _prims.Clear();
        _primBounds.Clear();
        _touchedTiles.Clear();

        // 1. Gather 3D limb primitives from characters near the camera
        Core.World.Query(in CharactersQuery, (Entity e, ref CombatMovementComponent mov, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) != camSlot) return;
            if ((t.Position - eye).LengthSquared > GatherRadius * GatherRadius) return;

            Vector3 worldVel = Vector3.Zero;
            if (_prevCharPos.TryGetValue(e, out var prevPos))
                worldVel = ((t.Position - prevPos) / dt).ToFloat();
            _prevCharPos[e] = t.Position;
            Vector3 velInPlanet = frame.InWay(worldVel.ToDouble()).ToFloat();

            bool addedFromSkeleton = false;
            if (e.Has<SkeletonComponent>())
            {
                ref var skel = ref e.Get<SkeletonComponent>();
                if (skel.BoneEntities != null && skel.BoneEntities.Length > 0)
                {
                    addedFromSkeleton = true;
                    // Feet & ankles: crisp left/right footprints (with real gap between legs!) + strong grass parting
                    AddBonePrimitive(skel, "LeftFoot", "LeftToeBase", 0.14f, 0.24f, 1.0f, 1.0f, 0.85f, velInPlanet, frame, eyeInPlanet);
                    AddBonePrimitive(skel, "RightFoot", "RightToeBase", 0.14f, 0.24f, 1.0f, 1.0f, 0.85f, velInPlanet, frame, eyeInPlanet);
                    // Shins & knees: part tall grass smoothly, and stamp snow/sand when kneeling/crawling!
                    AddBonePrimitive(skel, "LeftLeg", "LeftFoot", 0.14f, 0.18f, 0.75f, 0.90f, 0.90f, velInPlanet, frame, eyeInPlanet);
                    AddBonePrimitive(skel, "RightLeg", "RightFoot", 0.14f, 0.18f, 0.75f, 0.90f, 0.90f, velInPlanet, frame, eyeInPlanet);
                    // Hips, spine, forearms: zero ground footprints when standing (fails 3D height check!), carves body trail when prone/ragdolled!
                    AddBonePrimitive(skel, "Hips", "Spine2", 0.24f, 0.22f, 0.85f, 1.0f, 0.95f, velInPlanet, frame, eyeInPlanet);
                    AddBonePrimitive(skel, "LeftForeArm", "LeftHand", 0.11f, 0.18f, 0.65f, 0.75f, 0.85f, velInPlanet, frame, eyeInPlanet);
                    AddBonePrimitive(skel, "RightForeArm", "RightHand", 0.11f, 0.18f, 0.65f, 0.75f, 0.85f, velInPlanet, frame, eyeInPlanet);
                }
            }

            if (!addedFromSkeleton)
            {
                // Fallback: two foot capsules offset by stance width + body capsule
                var pInPlanet = frame.In(t.Position);
                var up = Vector3D.Normalize(pInPlanet).ToFloat();
                var pRel = (pInPlanet - eyeInPlanet).ToFloat();
                AddPrimitive(pRel - up * 0.85f, pRel - up * 0.65f, 0.22f, 0.9f, velInPlanet, 0.22f, 0.9f, 1.0f, 0.9f, pInPlanet);
            }
        });

        // 2. Gather awake dynamic Bepu rigid bodies (wheels, vehicles, crates, debris) near the surface
        var sets = _physics.Simulation.Bodies.Sets;
        if (sets.Length > 0 && sets[0].Allocated)
        {
            ref var awake = ref sets[0];
            int count = Math.Min(awake.Count, 256);
            for (int i = 0; i < count && _prims.Count < SurfaceInteractionPass.MaxPrimitivesPerFrame - 4; i++)
            {
                var worldPos = _physics.Places.Out(awake.SolverStates[i].Motion.Pose.Position);
                if ((worldPos - eye).LengthSquared > GatherRadius * GatherRadius) continue;
                var localPos = frame.In(worldPos);
                double alt = localPos.Length - ground.Radius;
                if (alt > ground.Highest + 3.0 || alt < ground.Lowest - 2.0) continue;

                var vel = frame.InWay(awake.SolverStates[i].Motion.Velocity.Linear.ToDouble()).ToFloat();
                var rel = (localPos - eyeInPlanet).ToFloat();
                // Compact sphere/wheel stamper (true 3D vertical gap check ensures floating chassis don't stamp fake ground ruts!)
                AddPrimitive(rel, rel, 0.32f, 0.85f, vel, 0.20f, 0.85f, 0.95f, 0.95f, localPos);
            }
        }

        // Bin primitives into touched CubeSphere tiles
        for (int pIdx = 0; pIdx < _primBounds.Count; pIdx++)
        {
            var (centerLocal, rad) = _primBounds[pIdx];
            double len = centerLocal.Length;
            if (len < 1.0) continue;
            var dir = centerLocal / len;
            var (side, fx, fy) = CubeSphere.Place(dir);
            double tx = (fx + 1.0) * 0.5 * tilesPerSide;
            double ty = (fy + 1.0) * 0.5 * tilesPerSide;
            int pad = Math.Max(1, (int)Math.Ceiling((rad + 0.8) / tileWidth));

            for (int dy = -pad; dy <= pad; dy++)
            for (int dx = -pad; dx <= pad; dx++)
            {
                int ix = (int)Math.Floor(tx) + dx;
                int iy = (int)Math.Floor(ty) + dy;
                int cs = side, cx = ix, cy = iy;
                if (ix < 0 || iy < 0 || ix >= (int)tilesPerSide || iy >= (int)tilesPerSide)
                {
                    var wrap = CubeSphere.Direction(side, (ix + 0.5) * 2.0 / tilesPerSide - 1.0, (iy + 0.5) * 2.0 / tilesPerSide - 1.0);
                    var (ws, wx, wy) = CubeSphere.Place(wrap);
                    cs = ws;
                    cx = Math.Clamp((int)((wx + 1.0) * 0.5 * tilesPerSide), 0, (int)tilesPerSide - 1);
                    cy = Math.Clamp((int)((wy + 1.0) * 0.5 * tilesPerSide), 0, (int)tilesPerSide - 1);
                }

                var key = new SurfaceInteractionPass.TileKey(planetHash, (uint)cs, (uint)cx, (uint)cy);
                if (!_touchedTiles.TryGetValue(key, out var list))
                    _touchedTiles[key] = list = new List<int>(8);
                list.Add(pIdx);
                _activeDecaySet.Add(key);
            }
        }

        // Also decay nearby previously-touched tiles so grass springs back smoothly even after the player walks away
        var scratchPrims = new List<SurfaceInteractionPass.GpuInteractionPrimitive>(32);
        var decayRemove = new List<SurfaceInteractionPass.TileKey>();

        foreach (var (key, indices) in _touchedTiles)
        {
            int slot = _pass.AcquireSlot(key, out bool needsClear);
            scratchPrims.Clear();
            for (int i = 0; i < indices.Count; i++) scratchPrims.Add(_prims[indices[i]]);
            var job = BuildTileJob(ground, key, slot, needsClear, eyeInPlanet, tilesPerSide, (float)tileWidth, elasticDecay);
            _pass.AddTileJob(job, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(scratchPrims));
        }

        int decayBudget = 16;
        foreach (var key in _activeDecaySet)
        {
            if (decayBudget <= 0) break;
            if (_touchedTiles.ContainsKey(key)) continue;
            if (key.PlanetHash != planetHash) { decayRemove.Add(key); continue; }
            int slot = _pass.AcquireSlot(key, out bool needsClear);
            if (needsClear) { decayRemove.Add(key); continue; }
            var job = BuildTileJob(ground, key, slot, false, eyeInPlanet, tilesPerSide, (float)tileWidth, elasticDecay);
            _pass.AddTileJob(job, ReadOnlySpan<SurfaceInteractionPass.GpuInteractionPrimitive>.Empty);
            decayBudget--;
        }
        for (int i = 0; i < decayRemove.Count; i++) _activeDecaySet.Remove(decayRemove[i]);
    }

    private void AddBonePrimitive(
        in SkeletonComponent skel,
        string boneA,
        string boneB,
        float radius,
        float maxGroundGap,
        float footprintWeight,
        float grassWeight,
        float grassMaxH,
        Vector3 velInPlanet,
        in PlanetFrame frame,
        in Vector3D<double> anchor)
    {
        if (_prims.Count >= SurfaceInteractionPass.MaxPrimitivesPerFrame) return;
        if (!TryGetBoneWorldPos(skel, boneA, out var wA)) return;
        if (!TryGetBoneWorldPos(skel, boneB, out var wB)) wB = wA;

        var pA = frame.In(wA);
        var pB = frame.In(wB);
        var mid = (pA + pB) * 0.5;
        AddPrimitive((pA - anchor).ToFloat(), (pB - anchor).ToFloat(), radius, 1f, velInPlanet, maxGroundGap, footprintWeight, grassWeight, grassMaxH, mid);
    }

    private bool TryGetBoneWorldPos(in SkeletonComponent skel, string name, out Vector3D<double> pos)
    {
        pos = default;
        var bones = skel.BoneEntities;
        if (bones == null) return false;
        for (int i = 0; i < bones.Length; i++)
        {
            var b = bones[i];
            if (b == Entity.Null || !Core.World.IsAlive(b) || !Core.World.Has<BoneComponent>(b)) continue;
            string? bName = Core.World.Get<BoneComponent>(b).BoneName;
            if (bName != null && bName.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                if (Core.World.Has<TransformComponent>(b))
                {
                    pos = Core.World.Get<TransformComponent>(b).WorldMatrix.GetTranslation();
                    return true;
                }
            }
        }
        return false;
    }

    private void AddPrimitive(
        Vector3 p0Rel, Vector3 p1Rel, float radius, float strength, Vector3 velPlanet,
        float maxGroundGap, float footprintWeight, float grassWeight, float grassMaxH, Vector3D<double> centerPlanet)
    {
        if (_prims.Count >= SurfaceInteractionPass.MaxPrimitivesPerFrame) return;
        _prims.Add(new SurfaceInteractionPass.GpuInteractionPrimitive
        {
            P0Radius = new Vector4(p0Rel, radius),
            P1Strength = new Vector4(p1Rel, strength),
            VelGroundGap = new Vector4(velPlanet, maxGroundGap),
            Weights = new Vector4(footprintWeight, grassWeight, grassMaxH, 0f)
        });
        _primBounds.Add((centerPlanet, radius + Vector3.Distance(p0Rel, p1Rel) * 0.5f));
    }

    private static SurfaceInteractionPass.GpuTileJob BuildTileJob(
        PlanetGround ground,
        SurfaceInteractionPass.TileKey key,
        int slot,
        bool clear,
        in Vector3D<double> anchor,
        uint tilesPerSide,
        float tileWidth,
        float elasticDecay)
    {
        double u0 = key.TileX * 2.0 / tilesPerSide - 1.0;
        double u1 = (key.TileX + 1u) * 2.0 / tilesPerSide - 1.0;
        double v0 = key.TileY * 2.0 / tilesPerSide - 1.0;
        double v1 = (key.TileY + 1u) * 2.0 / tilesPerSide - 1.0;

        var anchorPos = anchor;
        Vector3 Corner(double u, double v)
        {
            var d = CubeSphere.Direction((int)key.Side, u, v);
            var p = d * (ground.Radius + ground.HeightOf(d));
            return (p - anchorPos).ToFloat();
        }

        var c00 = Corner(u0, v0);
        var c10 = Corner(u1, v0);
        var c01 = Corner(u0, v1);
        var c11 = Corner(u1, v1);

        var centerDir = CubeSphere.Direction((int)key.Side, (u0 + u1) * 0.5, (v0 + v1) * 0.5).ToFloat();
        var (_, axisX, axisY) = CubeSphere.Axes((int)key.Side);
        var tanU = Vector3.Normalize(axisX.ToFloat() - centerDir * Vector3.Dot(axisX.ToFloat(), centerDir));
        var tanV = Vector3.Normalize(axisY.ToFloat() - centerDir * Vector3.Dot(axisY.ToFloat(), centerDir));

        return new SurfaceInteractionPass.GpuTileJob
        {
            Corner00 = new Vector4(c00, slot),
            Corner10 = new Vector4(c10, clear ? 1f : 0f),
            Corner01 = new Vector4(c01, 0f),
            Corner11 = new Vector4(c11, 0f),
            UpAndWidth = new Vector4(centerDir, tileWidth),
            TanU = new Vector4(tanU, elasticDecay),
            TanV = new Vector4(tanV, 0f)
        };
    }
}
