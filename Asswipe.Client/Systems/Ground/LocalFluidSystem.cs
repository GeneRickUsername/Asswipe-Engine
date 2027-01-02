using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>
/// Feeds <see cref="LocalFluidPass"/> each frame with camera-snapped curved-planet bathymetry/elevation snapshots
/// (built asynchronously on background threads when the camera walks) and compact dynamic wake/wind impulses
/// from characters, physics bodies, and <see cref="WindSystem"/> wormhole drafts.
/// </summary>
public sealed class LocalFluidSystem : EntitySystem
{
    private const float SeaTexelMeters  = LocalFluidPass.SeaSpanMeters  / LocalFluidPass.GridSize; // 0.50 m
    private const float WindTexelMeters = LocalFluidPass.WindSpanMeters / LocalFluidPass.GridSize; // 1.25 m
    private const float TerrainRefreshMeters = 6f;

    [Dependency] private LocalFluidPass _pass = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private WindSystem _wind = default!;

    private static readonly QueryDescription Movers = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private sealed record TerrainSnapshot(Entity Planet, Vector3D<double> SeaAnchor, Vector3D<double> WindAnchor, Vector2[] SeaGrid, Vector2[] WindGrid, bool Reset);

    private readonly ConcurrentQueue<TerrainSnapshot> _ready = new();
    private readonly List<LocalFluidPass.GpuFluidImpulse> _seaImpulses = new(LocalFluidPass.MaxImpulses);
    private readonly List<LocalFluidPass.GpuFluidImpulse> _windImpulses = new(LocalFluidPass.MaxImpulses);

    private Entity _planet = Entity.Null;
    private Vector3D<double> _seaAnchor, _windAnchor, _lastTerrainAnchor;
    private Vector3 _tanU = Vector3.UnitX, _tanV = Vector3.UnitZ, _up = Vector3.UnitY;
    private bool _hasAnchor;
    private bool _buildingTerrain;
    private float _time;

    /// <summary>Prevailing local wind vector in world space (m/s), aligned with OceanComponent WindSpeed/WindAngle.</summary>
    public Vector3 PrevailingWindWorld { get; private set; } = new(6f, 0f, 2f);
    public float PrevailingWindSpeed { get; private set; } = 6.5f;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Runs before VulkanRenderSystem (Order 0) alongside GrassSystem &amp; SurfaceInteractionSystem.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        if (RenderFrameContext.SimComputeDeltaTime > 0f) deltaTime = RenderFrameContext.SimComputeDeltaTime;
        _time += Math.Clamp(deltaTime, 0f, 0.05f);

        // Drain any completed async terrain height/slope snapshots
        while (_ready.TryDequeue(out var snap))
        {
            _buildingTerrain = false;
            if (snap.Planet == _planet)
                _pass.QueueTerrainUpload(snap.SeaGrid, snap.WindGrid, snap.Reset);
        }

        var eye = RenderFrameContext.Eye;
        var planet = _ground.Nearest(eye, out var frame);
        if (planet == Entity.Null || !Core.World.IsAlive(planet))
        {
            _pass.StageFrame(default, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, deltaTime);
            return;
        }

        var settings = planet.Get<PlanetComponent>();
        var ground = _ground.Soon(settings);
        if (ground == null)
        {
            _pass.StageFrame(default, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, deltaTime);
            return;
        }

        var eyeLocal = frame.In(eye);
        double eyeDist = eyeLocal.Length;
        double seaLevelRadius = SeaSystem.Level(settings, ground);
        double altAboveSea = eyeDist - seaLevelRadius;
        if (altAboveSea > 260.0 || eyeDist < 10.0)
        {
            _pass.StageFrame(default, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, ReadOnlySpan<LocalFluidPass.GpuFluidImpulse>.Empty, deltaTime);
            return;
        }

        var eyeDir = eyeLocal / eyeDist;
        var surfacePt = eyeDir * seaLevelRadius;
        bool switchedPlanet = !_hasAnchor || _planet != planet || Vector3D.Distance(surfacePt, _seaAnchor) > LocalFluidPass.SeaSpanMeters * 0.45;

        int seaScrollU = 0, seaScrollV = 0;
        int windScrollU = 0, windScrollV = 0;

        if (switchedPlanet)
        {
            _planet = planet;
            _hasAnchor = true;
            _up = eyeDir.ToFloat();
            Vector3 refAx = MathF.Abs(_up.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitX;
            _tanU = Vector3.Normalize(Vector3.Cross(refAx, _up));
            _tanV = Vector3.Cross(_up, _tanU);
            _seaAnchor = surfacePt;
            _windAnchor = surfacePt;
            _lastTerrainAnchor = surfacePt;
            QueueTerrainBuild(planet, ground, settings, _seaAnchor, _windAnchor, _tanU, _tanV, reset: true);
        }
        else
        {
            // Integer texel scroll preserves wakes, ripples, and wet-sand trails losslessly as the player walks!
            var dSea = (surfacePt - _seaAnchor).ToFloat();
            seaScrollU = (int)MathF.Truncate(Vector3.Dot(dSea, _tanU) / SeaTexelMeters);
            seaScrollV = (int)MathF.Truncate(Vector3.Dot(dSea, _tanV) / SeaTexelMeters);
            if (seaScrollU != 0 || seaScrollV != 0)
            {
                var moved = _seaAnchor + (_tanU * (seaScrollU * SeaTexelMeters) + _tanV * (seaScrollV * SeaTexelMeters)).ToDouble();
                _seaAnchor = Vector3D.Normalize(moved) * seaLevelRadius;
            }

            var dWind = (surfacePt - _windAnchor).ToFloat();
            windScrollU = (int)MathF.Truncate(Vector3.Dot(dWind, _tanU) / WindTexelMeters);
            windScrollV = (int)MathF.Truncate(Vector3.Dot(dWind, _tanV) / WindTexelMeters);
            if (windScrollU != 0 || windScrollV != 0)
            {
                var moved = _windAnchor + (_tanU * (windScrollU * WindTexelMeters) + _tanV * (windScrollV * WindTexelMeters)).ToDouble();
                _windAnchor = Vector3D.Normalize(moved) * seaLevelRadius;
            }

            // Re-orient local tangent basis smoothly to match new anchor normal
            _up = Vector3D.Normalize(_seaAnchor).ToFloat();
            _tanU = Vector3.Normalize(_tanU - _up * Vector3.Dot(_tanU, _up));
            _tanV = Vector3.Cross(_up, _tanU);

            if (!_buildingTerrain && Vector3D.Distance(_seaAnchor, _lastTerrainAnchor) > TerrainRefreshMeters)
            {
                _lastTerrainAnchor = _seaAnchor;
                QueueTerrainBuild(planet, ground, settings, _seaAnchor, _windAnchor, _tanU, _tanV, reset: false);
            }
        }

        // Prevailing wind from OceanComponent (matches ocean.glsl east-round-planet WindAngle so waves, grass & trees all sync!)
        float windSpeed = 7.5f;
        float windAngleRad = float.DegreesToRadians(20f);
        if (planet.Has<OceanComponent>())
        {
            var oc = planet.Get<OceanComponent>();
            windSpeed = Math.Clamp(oc.WindSpeed, 0.5f, 28f);
            windAngleRad = float.DegreesToRadians(oc.WindAngle);
        }
        Vector3 east = Vector3.Normalize(Vector3.Cross(MathF.Abs(_up.Y) < 0.92f ? Vector3.UnitY : Vector3.UnitX, _up));
        Vector3 north = Vector3.Cross(_up, east);
        Vector3 windPlanet = (east * MathF.Cos(windAngleRad) + north * MathF.Sin(windAngleRad)) * windSpeed;
        float baseWindU = Vector3.Dot(windPlanet, _tanU);
        float baseWindV = Vector3.Dot(windPlanet, _tanV);
        PrevailingWindWorld = frame.OutWay(windPlanet.ToDouble()).ToFloat();
        PrevailingWindSpeed = windSpeed;

        // Collect compact local fluid impulses (characters, moving physics bodies, wormhole air drafts)
        _seaImpulses.Clear();
        _windImpulses.Clear();
        double seaHalf = LocalFluidPass.SeaSpanMeters * 0.48;
        double windHalf = LocalFluidPass.WindSpanMeters * 0.48;
        var invPlanetRot = Quaternion.Inverse(frame.TurnFloat);

        Core.World.Query(in Movers, (ref CombatMovementComponent move, ref TransformComponent t) =>
        {
            if (_seaImpulses.Count >= LocalFluidPass.MaxImpulses && _windImpulses.Count >= LocalFluidPass.MaxImpulses) return;
            var localPos = frame.In(t.Position);
            double hAboveSea = localPos.Length - seaLevelRadius;
            Vector3 localVel = Vector3.Transform(move.Velocity, invPlanetRot);
            float vU = Vector3.Dot(localVel, _tanU);
            float vV = Vector3.Dot(localVel, _tanV);
            float vUp = Vector3.Dot(localVel, _up);
            float spd = localVel.Length();
            if (spd < 0.15f && Math.Abs(hAboveSea) > 1.8) return;

            var dSea = (localPos - _seaAnchor).ToFloat();
            float sU = Vector3.Dot(dSea, _tanU), sV = Vector3.Dot(dSea, _tanV);
            if (_seaImpulses.Count < LocalFluidPass.MaxImpulses && MathF.Abs(sU) < seaHalf && MathF.Abs(sV) < seaHalf && hAboveSea > -2.4 && hAboveSea < 1.6)
            {
                _seaImpulses.Add(new LocalFluidPass.GpuFluidImpulse
                {
                    PosRadius = new Vector4(sU, sV, 0.55f, (float)hAboveSea),
                    VelMeta = new Vector4(vU, vV, vUp, 0.85f)
                });
            }

            var dWind = (localPos - _windAnchor).ToFloat();
            float wU = Vector3.Dot(dWind, _tanU), wV = Vector3.Dot(dWind, _tanV);
            if (_windImpulses.Count < LocalFluidPass.MaxImpulses && spd > 0.6f && MathF.Abs(wU) < windHalf && MathF.Abs(wV) < windHalf)
            {
                _windImpulses.Add(new LocalFluidPass.GpuFluidImpulse
                {
                    PosRadius = new Vector4(wU, wV, 0.85f, (float)hAboveSea),
                    VelMeta = new Vector4(vU, vV, vUp, -0.75f) // negative = wind-only
                });
            }
        });

        // Dynamic active physics bodies (crates, boats, ragdolls, vehicles)
        ref var activeBodies = ref _physics.Simulation.Bodies.ActiveSet;
        int bodyLimit = Math.Min(activeBodies.Count, 128);
        for (int i = 0; i < bodyLimit && (_seaImpulses.Count < LocalFluidPass.MaxImpulses || _windImpulses.Count < LocalFluidPass.MaxImpulses); i++)
        {
            var handle = activeBodies.IndexToHandle[i];
            var body = _physics.Simulation.Bodies[handle];
            if (body.Kinematic) continue;
            Vector3 velW = body.Velocity.Linear;
            float spd = velW.Length();
            if (spd < 0.25f) continue;

            var worldPos = _physics.Places.Out(body.Pose.Position);
            var localPos = frame.In(worldPos);
            double hAboveSea = localPos.Length - seaLevelRadius;
            var box = body.BoundingBox;
            float rad = Math.Clamp((box.Max - box.Min).Length() * 0.35f, 0.35f, 4.5f);

            Vector3 localVel = Vector3.Transform(velW, invPlanetRot);
            float vU = Vector3.Dot(localVel, _tanU), vV = Vector3.Dot(localVel, _tanV), vUp = Vector3.Dot(localVel, _up);

            var dSea = (localPos - _seaAnchor).ToFloat();
            float sU = Vector3.Dot(dSea, _tanU), sV = Vector3.Dot(dSea, _tanV);
            if (_seaImpulses.Count < LocalFluidPass.MaxImpulses && MathF.Abs(sU) < seaHalf && MathF.Abs(sV) < seaHalf && hAboveSea > -(rad + 1.5f) && hAboveSea < rad + 1.0f)
            {
                _seaImpulses.Add(new LocalFluidPass.GpuFluidImpulse
                {
                    PosRadius = new Vector4(sU, sV, rad, (float)hAboveSea),
                    VelMeta = new Vector4(vU, vV, vUp, 0.70f)
                });
            }

            if (_windImpulses.Count < LocalFluidPass.MaxImpulses && spd > 2.0f)
            {
                var dWind = (localPos - _windAnchor).ToFloat();
                float wU = Vector3.Dot(dWind, _tanU), wV = Vector3.Dot(dWind, _tanV);
                if (MathF.Abs(wU) < windHalf && MathF.Abs(wV) < windHalf)
                {
                    _windImpulses.Add(new LocalFluidPass.GpuFluidImpulse
                    {
                        PosRadius = new Vector4(wU, wV, rad, (float)hAboveSea),
                        VelMeta = new Vector4(vU, vV, vUp, -0.65f)
                    });
                }
            }
        }

        // Wormhole air drafts & vents from WindSystem (if active)
        if (_wind.Field.Any && _windImpulses.Count < LocalFluidPass.MaxImpulses)
        {
            var localEyeWind = _wind.Field.At(eye, out _);
            float wSpd = localEyeWind.Length();
            if (wSpd > 0.5f)
            {
                Vector3 wLoc = Vector3.Transform(localEyeWind, invPlanetRot);
                _windImpulses.Add(new LocalFluidPass.GpuFluidImpulse
                {
                    PosRadius = new Vector4(0f, 0f, 6f, (float)altAboveSea),
                    VelMeta = new Vector4(Vector3.Dot(wLoc, _tanU), Vector3.Dot(wLoc, _tanV), 0f, -1.0f)
                });
            }
        }

        // Merge sea & wind impulse counts cleanly (sea uses positive strength, wind uses abs(strength) across its list)
        var ubo = new LocalFluidPass.LocalFluidParamsUbo
        {
            SeaAnchorAndSize  = new Vector4(_seaAnchor.ToFloat(), LocalFluidPass.SeaSpanMeters),
            WindAnchorAndSize = new Vector4(_windAnchor.ToFloat(), LocalFluidPass.WindSpanMeters),
            TanU              = new Vector4(_tanU, (float)seaLevelRadius),
            TanV              = new Vector4(_tanV, _time),
            UpAndActive       = new Vector4(_up, 1f),
            BaseWind          = new Vector4(baseWindU, baseWindV, windSpeed, Math.Clamp(deltaTime, 0.002f, 0.033f)),
            ScrollAndSubstep  = new Vector4(seaScrollU, seaScrollV, windScrollU, windScrollV),
            PlanetInfo        = new Vector4(settings.Radius, settings.MaxElevationInMeters, ground.SeaLevelRatio, Math.Max(_seaImpulses.Count, _windImpulses.Count))
        };

        bool seaActive = altAboveSea < 28.0 && ground.SeaLevelRatio > 0.001f;
        _pass.StageFrame(ubo,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_seaImpulses),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_windImpulses),
            deltaTime,
            requestClear: switchedPlanet,
            seaActive: seaActive);
    }

    private void QueueTerrainBuild(Entity planet, PlanetGround ground, PlanetComponent settings, Vector3D<double> seaAnchor, Vector3D<double> windAnchor, Vector3 tanU, Vector3 tanV, bool reset)
    {
        _buildingTerrain = true;
        double seaM = ground.SeaLevelMeters;
        Task.Run(() =>
        {
            var seaGrid  = SampleTerrainGrid(ground, seaM, seaAnchor,  tanU, tanV, LocalFluidPass.SeaSpanMeters);
            var windGrid = SampleTerrainGrid(ground, seaM, windAnchor, tanU, tanV, LocalFluidPass.WindSpanMeters);
            _ready.Enqueue(new TerrainSnapshot(planet, seaAnchor, windAnchor, seaGrid, windGrid, reset));
        });
    }

    private static Vector2[] SampleTerrainGrid(PlanetGround ground, double seaM, Vector3D<double> anchor, Vector3 tanU, Vector3 tanV, float span)
    {
        const int N = LocalFluidPass.GridSize;
        var grid = new Vector2[N * N];
        float step = span / N;
        double invR = 1.0 / ground.Radius;
        for (int y = 0; y < N; y++)
        {
            float vM = ((y + 0.5f) / N - 0.5f) * span;
            for (int x = 0; x < N; x++)
            {
                float uM = ((x + 0.5f) / N - 0.5f) * span;
                var dir = Vector3D.Normalize(anchor + (tanU * uM + tanV * vM).ToDouble());
                float h = ground.HeightOf(dir);
                float hU = ground.HeightOf(Vector3D.Normalize(dir + tanU.ToDouble() * (step * invR)));
                float hV = ground.HeightOf(Vector3D.Normalize(dir + tanV.ToDouble() * (step * invR)));
                float du = (hU - h) / step, dv = (hV - h) / step;
                float slope = 1f - 1f / MathF.Sqrt(1f + du * du + dv * dv);
                grid[y * N + x] = new Vector2((float)(h - seaM), slope);
            }
        }
        return grid;
    }
}
