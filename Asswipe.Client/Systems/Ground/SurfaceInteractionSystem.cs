using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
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
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Collects 3D analytic capsule/sphere primitives from articulated skeleton limbs (feet, toes, shins, thighs,
/// torso, forearms, hands — using <see cref="SkeletonHierarchy.BoneMap"/> so every creature's live rig works!)
/// and non-character dynamic rigid bodies (wheels, vehicles, crates, debris).
/// Stages active CubeSphere spatial-hash tiles for <see cref="SurfaceInteractionPass"/> with true 3D vertical
/// clearance checks so standing legs, floating chassis, and bridges never stamp fake footprints underneath.
/// Also handles the <c>F9</c> on-ground debug overlay toggle (0 = Off, 1 = Interaction Field, 2 = Terrain Heightmap).
/// </summary>
public sealed class SurfaceInteractionSystem : EntitySystem
{
    private const double GatherRadius = 48.0;

    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SurfaceInteractionPass _pass = default!;

    private static readonly QueryDescription SkeletonsQuery = new QueryDescription().WithAll<SkeletonComponent, TransformComponent>();
    private static readonly QueryDescription DynamicPropsQuery = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>()
        .WithNone<CombatMovementComponent, SkeletonComponent>();

    private readonly struct CachedTileGeo
    {
        public readonly Vector3D<double> P00, P10, P01, P11;
        public readonly Vector3 CenterDir, TanU, TanV;

        public CachedTileGeo(Vector3D<double> p00, Vector3D<double> p10, Vector3D<double> p01, Vector3D<double> p11, Vector3 centerDir, Vector3 tanU, Vector3 tanV)
        {
            P00 = p00; P10 = p10; P01 = p01; P11 = p11;
            CenterDir = centerDir; TanU = tanU; TanV = tanV;
        }
    }

    private readonly List<SurfaceInteractionPass.GpuInteractionPrimitive> _prims = new(128);
    private readonly List<(Vector3D<double> Center, float Radius)> _primBounds = new(128);
    private readonly Dictionary<SurfaceInteractionPass.TileKey, List<int>> _touchedTiles = new(32);
    private readonly Stack<List<int>> _listPool = new(32);
    private readonly Dictionary<SurfaceInteractionPass.TileKey, CachedTileGeo> _tileGeoCache = new(256);
    private readonly Dictionary<Entity, Vector3D<double>> _prevPos = new(64);
    private readonly Dictionary<Entity, Vector3D<double>> _prevBonePos = new(256);
    private readonly Dictionary<Entity, (int Frame, Dictionary<string, Entity> Bones)> _boneMapCache = new(32);
    private readonly HashSet<SurfaceInteractionPass.TileKey> _activeDecaySet = new(64);
    private readonly List<SurfaceInteractionPass.GpuInteractionPrimitive> _scratchPrims = new(40);
    private readonly List<SurfaceInteractionPass.TileKey> _decayRemove = new(16);
    private readonly List<Entity> _genericBones = new(32);
    private int _frameTick;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs before GrassPass and VulkanRenderSystem.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        if (Input.IsKeyPressedRaw(Key.F9) && !Input.IsKeyboardCapturedByUi)
        {
            _pass.DebugVisualizeMode = (_pass.DebugVisualizeMode + 1u) % 3u;
            string label = _pass.DebugVisualizeMode switch
            {
                1u => "Interaction Field (Cyan=Footprints/Ruts, RG=Grass Push, Magenta=Crush, Grid=Tiles)",
                2u => "Terrain POM Heightmap",
                _ => "Off"
            };
            LogInfo($"[GroundDebug] F9 overlay -> Mode {_pass.DebugVisualizeMode}: {label}");
        }

        float effDt = RenderFrameContext.SimComputeDeltaTime > 0f ? RenderFrameContext.SimComputeDeltaTime : deltaTime;
        float dt = Math.Clamp(effDt, 0.001f, 0.05f);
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
        float elasticDecay = MathF.Exp(-dt * 0.24f);

        _frameTick++;
        _prims.Clear();
        _primBounds.Clear();
        foreach (var l in _touchedTiles.Values) { l.Clear(); _listPool.Push(l); }
        _touchedTiles.Clear();

        // 1. Gather exact 3D limb capsules from every articulated skeleton (players, NPCs, ragdolls, creatures)
        if (_prevBonePos.Count > 2048) _prevBonePos.Clear();
        if (_boneMapCache.Count > 128) _boneMapCache.Clear();
        Core.World.Query(in SkeletonsQuery, (Entity e, ref SkeletonComponent skel, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) != camSlot) return;
            if ((t.Position - eye).LengthSquared > GatherRadius * GatherRadius) return;

            Vector3 worldVel = Vector3.Zero;
            if (_prevPos.TryGetValue(e, out var prevPos))
                worldVel = ((t.Position - prevPos) / dt).ToFloat();
            _prevPos[e] = t.Position;
            Vector3 rootVelPlanet = frame.InWay(worldVel.ToDouble()).ToFloat();

            if (!_boneMapCache.TryGetValue(e, out var cachedBones) || _frameTick - cachedBones.Frame >= 60)
            {
                cachedBones = (_frameTick, SkeletonHierarchy.BoneMap(e));
                _boneMapCache[e] = cachedBones;
            }
            var bones = cachedBones.Bones;
            if (bones.Count == 0) return;

            bool isHumanoid = bones.ContainsKey("foot.L") || bones.ContainsKey("foot.R") || bones.ContainsKey("hips");
            if (isHumanoid)
            {
                // Feet & toes: crisp anatomically-sized left/right footprints with true per-bone strike/push velocity for raised lips!
                AddBoneSegment(bones, "foot.L", "toe.L", 0.068f, 0.16f, 1.0f, 1.0f, 0.90f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "foot.R", "toe.R", 0.068f, 0.16f, 1.0f, 1.0f, 0.90f, rootVelPlanet, dt, frame, eyeInPlanet);

                // Shins: part waist-high grass cleanly while standing; stamp knee/shin prints ONLY when kneeling/prone!
                AddBoneSegment(bones, "shin.L", "foot.L", 0.062f, 0.12f, 0.85f, 0.95f, 0.95f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "shin.R", "foot.R", 0.062f, 0.12f, 0.85f, 0.95f, 0.95f, rootVelPlanet, dt, frame, eyeInPlanet);

                // Thighs: part tall grass smoothly around upper legs; stamp thighs ONLY when prone/sitting!
                AddBoneSegment(bones, "thigh.L", "shin.L", 0.082f, 0.12f, 0.80f, 0.90f, 1.05f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "thigh.R", "shin.R", 0.082f, 0.12f, 0.80f, 0.90f, 1.05f, rootVelPlanet, dt, frame, eyeInPlanet);

                // Pelvis, torso, and head: zero ground footprints when upright (fails 3D gap check!), full body outline when prone/ragdolled!
                AddBoneSegment(bones, "hips", "chest", 0.135f, 0.16f, 0.95f, 0.95f, 1.15f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "chest", "head", 0.095f, 0.16f, 0.80f, 0.70f, 1.05f, rootVelPlanet, dt, frame, eyeInPlanet);

                // Arms & forearms: sweep waist-high grass and carve crawl hand/elbow prints when prone!
                AddBoneSegment(bones, "upper_arm.L", "forearm.L", 0.055f, 0.12f, 0.70f, 0.80f, 1.00f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "forearm.L", "hand.L",      0.052f, 0.12f, 0.75f, 0.85f, 0.95f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "upper_arm.R", "forearm.R", 0.055f, 0.12f, 0.70f, 0.80f, 1.00f, rootVelPlanet, dt, frame, eyeInPlanet);
                AddBoneSegment(bones, "forearm.R", "hand.R",      0.052f, 0.12f, 0.75f, 0.85f, 0.95f, rootVelPlanet, dt, frame, eyeInPlanet);
            }
            else
            {
                // Generic articulated creature fallback (bugs, quadrupeds, custom rigs): stamp parent->child bone capsules
                _genericBones.Clear();
                SkeletonHierarchy.CollectSubtree(e, _genericBones, includeRoot: false, bonesOnly: true);
                int maxBones = Math.Min(_genericBones.Count, 24);
                for (int i = 0; i < maxBones && _prims.Count < SurfaceInteractionPass.MaxPrimitivesPerFrame; i++)
                {
                    var b = _genericBones[i];
                    if (!Core.World.Has<TransformComponent>(b)) continue;
                    var wB = Core.World.Get<TransformComponent>(b).WorldMatrix.GetTranslation();
                    var wA = wB;
                    if (Core.World.Has<ParentComponent>(b))
                    {
                        var parent = Core.World.Get<ParentComponent>(b).Parent;
                        if (Core.World.IsAlive(parent) && Core.World.Has<BoneComponent>(parent) && Core.World.Has<TransformComponent>(parent))
                            wA = Core.World.Get<TransformComponent>(parent).WorldMatrix.GetTranslation();
                    }
                    var pA = frame.In(wA);
                    var pB = frame.In(wB);
                    AddPrimitive((pA - eyeInPlanet).ToFloat(), (pB - eyeInPlanet).ToFloat(), 0.075f, 1f, rootVelPlanet, 0.14f, 0.85f, 0.90f, 0.95f, (pA + pB) * 0.5);
                }
            }
        });

        // 2. Gather NON-character dynamic physics bodies (wheels, vehicles, crates, debris — never player capsules!)
        Core.World.Query(in DynamicPropsQuery, (Entity e, ref RigidBodyComponent rb, ref TransformComponent t) =>
        {
            if (_prims.Count >= SurfaceInteractionPass.MaxPrimitivesPerFrame - 4) return;
            if (_spaces.SlotOf(e) != camSlot) return;
            if ((t.Position - eye).LengthSquared > GatherRadius * GatherRadius) return;
            if (!_physics.Simulation.Bodies.BodyExists(rb.Handle)) return;

            var bRef = _physics.Simulation.Bodies.GetBodyReference(rb.Handle);
            if (!bRef.Awake) return;

            var localPos = frame.In(t.Position);
            double alt = localPos.Length - ground.Radius;
            if (alt > ground.Highest + 3.0 || alt < ground.Lowest - 2.0) return;

            var vel = frame.InWay(bRef.Velocity.Linear.ToDouble()).ToFloat();
            var rel = (localPos - eyeInPlanet).ToFloat();
            // Compact sphere/wheel stamper (true 3D vertical gap check ensures floating chassis don't stamp fake ruts!)
            AddPrimitive(rel, rel, 0.28f, 0.90f, vel, 0.18f, 0.85f, 0.95f, 1.00f, localPos);
        });

        // Bin primitives into ONLY the tiles their actual footprint radius overlaps (typically 1-2 tiles instead of 9!)
        for (int pIdx = 0; pIdx < _primBounds.Count; pIdx++)
        {
            var (centerLocal, rad) = _primBounds[pIdx];
            double len = centerLocal.Length;
            if (len < 1.0) continue;
            var dir = centerLocal / len;
            var (side, fx, fy) = CubeSphere.Place(dir);
            double tx = (fx + 1.0) * 0.5 * tilesPerSide;
            double ty = (fy + 1.0) * 0.5 * tilesPerSide;
            double reachTiles = (rad + 0.35) / tileWidth;
            int minIx = (int)Math.Floor(tx - reachTiles);
            int maxIx = (int)Math.Floor(tx + reachTiles);
            int minIy = (int)Math.Floor(ty - reachTiles);
            int maxIy = (int)Math.Floor(ty + reachTiles);

            for (int iy = minIy; iy <= maxIy; iy++)
            for (int ix = minIx; ix <= maxIx; ix++)
            {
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
                    _touchedTiles[key] = list = _listPool.Count > 0 ? _listPool.Pop() : new List<int>(16);
                list.Add(pIdx);
                _activeDecaySet.Add(key);
            }
        }

        // Decay nearby previously-touched tiles so grass springs back smoothly after characters move away
        _decayRemove.Clear();

        foreach (var (key, indices) in _touchedTiles)
        {
            int slot = _pass.AcquireSlot(key, out bool needsClear);
            _scratchPrims.Clear();
            for (int i = 0; i < indices.Count; i++) _scratchPrims.Add(_prims[indices[i]]);
            var job = BuildTileJob(ground, key, slot, needsClear, eyeInPlanet, tilesPerSide, (float)tileWidth, elasticDecay);
            _pass.AddTileJob(job, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_scratchPrims));
        }

        int decayBudget = 16;
        foreach (var key in _activeDecaySet)
        {
            if (decayBudget <= 0) break;
            if (_touchedTiles.ContainsKey(key)) continue;
            if (key.PlanetHash != planetHash) { _decayRemove.Add(key); continue; }
            int slot = _pass.AcquireSlot(key, out bool needsClear);
            if (needsClear) { _decayRemove.Add(key); continue; }
            var job = BuildTileJob(ground, key, slot, false, eyeInPlanet, tilesPerSide, (float)tileWidth, elasticDecay);
            _pass.AddTileJob(job, ReadOnlySpan<SurfaceInteractionPass.GpuInteractionPrimitive>.Empty);
            decayBudget--;
        }
        for (int i = 0; i < _decayRemove.Count; i++) _activeDecaySet.Remove(_decayRemove[i]);
    }

    private void AddBoneSegment(
        Dictionary<string, Entity> bones,
        string boneA,
        string boneB,
        float radius,
        float maxGroundGap,
        float footprintWeight,
        float grassWeight,
        float grassMaxH,
        Vector3 fallbackVelPlanet,
        float dt,
        in PlanetFrame frame,
        in Vector3D<double> anchor)
    {
        if (_prims.Count >= SurfaceInteractionPass.MaxPrimitivesPerFrame) return;
        if (!TryBoneWorldPos(bones, boneA, out var entA, out var wA)) return;
        if (!TryBoneWorldPos(bones, boneB, out _, out var wB)) wB = wA;

        var midWorld = (wA + wB) * 0.5;
        Vector3 velPlanet = fallbackVelPlanet;
        if (_prevBonePos.TryGetValue(entA, out var prevMid))
        {
            var delta = midWorld - prevMid;
            if (delta.LengthSquared < 9.0) // ignore teleports (> 3 m in 1 frame)
            {
                velPlanet = frame.InWay(delta / dt).ToFloat();
                float spd = velPlanet.Length();
                if (spd > 12f) velPlanet *= 12f / spd;
            }
        }
        _prevBonePos[entA] = midWorld;

        var pA = frame.In(wA);
        var pB = frame.In(wB);
        var mid = (pA + pB) * 0.5;
        AddPrimitive((pA - anchor).ToFloat(), (pB - anchor).ToFloat(), radius, 1f, velPlanet, maxGroundGap, footprintWeight, grassWeight, grassMaxH, mid);
    }

    private bool TryBoneWorldPos(Dictionary<string, Entity> bones, string name, out Entity boneEntity, out Vector3D<double> pos)
    {
        boneEntity = Entity.Null;
        pos = default;
        if (!bones.TryGetValue(name, out var b)) return false;
        if (!Core.World.IsAlive(b) || !Core.World.Has<TransformComponent>(b)) return false;
        boneEntity = b;
        pos = Core.World.Get<TransformComponent>(b).WorldMatrix.GetTranslation();
        return true;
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

    private SurfaceInteractionPass.GpuTileJob BuildTileJob(
        PlanetGround ground,
        SurfaceInteractionPass.TileKey key,
        int slot,
        bool clear,
        in Vector3D<double> anchor,
        uint tilesPerSide,
        float tileWidth,
        float elasticDecay)
    {
        if (!_tileGeoCache.TryGetValue(key, out var geo))
        {
            if (_tileGeoCache.Count > 512) _tileGeoCache.Clear();
            double u0 = key.TileX * 2.0 / tilesPerSide - 1.0;
            double u1 = (key.TileX + 1u) * 2.0 / tilesPerSide - 1.0;
            double v0 = key.TileY * 2.0 / tilesPerSide - 1.0;
            double v1 = (key.TileY + 1u) * 2.0 / tilesPerSide - 1.0;

            Vector3D<double> CornerPlanet(double u, double v)
            {
                var d = CubeSphere.Direction((int)key.Side, u, v);
                return d * (ground.Radius + ground.HeightOf(d));
            }

            var p00 = CornerPlanet(u0, v0);
            var p10 = CornerPlanet(u1, v0);
            var p01 = CornerPlanet(u0, v1);
            var p11 = CornerPlanet(u1, v1);

            var centerDir = CubeSphere.Direction((int)key.Side, (u0 + u1) * 0.5, (v0 + v1) * 0.5).ToFloat();
            var (_, axisX, axisY) = CubeSphere.Axes((int)key.Side);
            var tanU = Vector3.Normalize(axisX.ToFloat() - centerDir * Vector3.Dot(axisX.ToFloat(), centerDir));
            var tanV = Vector3.Normalize(axisY.ToFloat() - centerDir * Vector3.Dot(axisY.ToFloat(), centerDir));

            geo = new CachedTileGeo(p00, p10, p01, p11, centerDir, tanU, tanV);
            _tileGeoCache[key] = geo;
        }

        return new SurfaceInteractionPass.GpuTileJob
        {
            Corner00 = new Vector4((geo.P00 - anchor).ToFloat(), slot),
            Corner10 = new Vector4((geo.P10 - anchor).ToFloat(), clear ? 1f : 0f),
            Corner01 = new Vector4((geo.P01 - anchor).ToFloat(), 0f),
            Corner11 = new Vector4((geo.P11 - anchor).ToFloat(), 0f),
            UpAndWidth = new Vector4(geo.CenterDir, tileWidth),
            TanU = new Vector4(geo.TanU, elasticDecay),
            TanV = new Vector4(geo.TanV, 0f)
        };
    }
}
