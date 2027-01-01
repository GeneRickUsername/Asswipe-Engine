using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.MeshSetup;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ground;

/// <summary>Keeps the drawn ground of the planets in the camera's space, and behind the wormhole it looks through, as fine as the camera is
/// near.</summary>
public sealed class GroundDrawSystem : EntitySystem
{
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private SceneRayTracingManager _rays = default!;
    [Dependency] private WormholePass _wormhole = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();

    private readonly Dictionary<Entity, GroundTree> _trees = new();
    /// <summary>Those of planets that went out of sight, and since when. One often looks back, as at a wormhole.</summary>
    private readonly Dictionary<Entity, (GroundTree Tree, double Since)> _resting = new();
    private readonly Dictionary<Entity, GroundLook> _looks = new();
    private readonly Dictionary<Entity, bool> _orbitalSpomMode = new();
    private readonly List<Entity> _planets = [];
    private readonly List<(int Slot, Vector3D<double> Eye)> _from = [];
    private readonly List<Vector3D<double>> _eyes = [];
    /// <summary>Seconds a planet out of sight keeps its ground.</summary>
    private const double KeptFor = 30;
    private double _time;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before VulkanRenderSystem draws it.</summary>
    public override int Order => -15;

    /// <summary>The planets that are drawn this frame.</summary>
    public IReadOnlyDictionary<Entity, GroundTree> Trees => _trees;

    public override void Update(float deltaTime)
    {
        var camera = RenderFrameContext.Eye;
        int slot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(RenderFrameContext.Eye);
        // The camera's own space first, then what is seen through a wormhole.
        _from.Clear();
        _from.Add((slot, camera));
        if (_wormhole.Sight is { } sight) foreach (var view in sight.Views) _from.Add((_spaces.SlotAt(view.From), view.From));
        _planets.Clear();
        _rays.Ground.Clear();
        _atmosphere.SpomMinStartMeters = 0f;
        _rays.AlsoAt = _ships.Slots.Any() ? at => _spaces.SlotAt(at) is var other && other != slot && _ships.Between(other, slot, out SpacePose seen) ? seen.Matrix : null : null;
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent _) => { if (_spaces.SlotOf(e) is var at && _from.Any(f => _ships.Between(at, f.Slot, out SpacePose _))) _planets.Add(e); });
        Rest(deltaTime);
        foreach (var planet in _planets)
        {
            var settings = planet.Get<PlanetComponent>();
            // The camera's own planet is needed at once. One behind a wormhole shows as soon as it is worked out.
            var currentGround = _spaces.SlotOf(planet) == slot ? _ground.Of(settings) : _ground.Soon(settings);
            if (currentGround == null) continue;
            if (_trees.TryGetValue(planet, out var tree) && !ReferenceEquals(tree.Ground, currentGround))
            {
                tree.Dispose();
                _trees.Remove(planet);
                _looks.Remove(planet);
                tree = null;
            }
            if (tree == null)
            {
                if (_resting.Remove(planet, out var rested))
                {
                    if (ReferenceEquals(rested.Tree.Ground, currentGround)) tree = rested.Tree;
                    else rested.Tree.Dispose();
                }
                if (tree == null)
                {
                    tree = new GroundTree(currentGround, settings.MaxElevationInMeters, _meshes);
                    Dress(planet);
                }
                _trees[planet] = tree;
            }
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            // From aboard a ship the planet moves, and its own coordinates stay.
            SpacePose? first = null;
            _eyes.Clear();
            foreach (var (at, eye) in _from)
            {
                if (!_ships.Between(at, _spaces.SlotOf(planet), out var pose)) continue;
                first ??= pose;
                _eyes.Add(frame.In(pose.Of(eye)));
            }

            // Origin-tiered SPOM fallback with hysteresis: keep razor-sharp GroundTree patches at surface & aerial altitudes,
            // seamlessly fill far horizons with the 2048x1024 fractal-coastline SPOM sphere, and drop all mesh patches in orbit!
            double maxPatchRange = double.PositiveInfinity;
            if (_atmosphere.IsSpomReadyFor(currentGround) && _eyes.Count > 0)
            {
                double minAlt = double.PositiveInfinity;
                foreach (var eyePos in _eyes)
                    minAlt = Math.Min(minAlt, eyePos.Length - (currentGround.Radius + currentGround.Highest));

                double surfaceTierCeiling = Math.Clamp(currentGround.Radius * 0.55, 18_000.0, 95_000.0);
                bool wasOrbital = _orbitalSpomMode.TryGetValue(planet, out bool prevOrb) && prevOrb;
                bool isOrbital = wasOrbital
                    ? minAlt > surfaceTierCeiling * 0.90
                    : minAlt > surfaceTierCeiling * 1.10;
                _orbitalSpomMode[planet] = isOrbital;

                if (isOrbital)
                {
                    maxPatchRange = 0.0;
                    _atmosphere.SpomMinStartMeters = 0f;
                }
                else
                {
                    double desiredRange = Math.Clamp(Math.Max(minAlt * 4.5, 24_000.0), 24_000.0, 110_000.0);
                    double maxCamReach = Math.Max(RenderFrameContext.CameraFar * 0.85, 1_000.0);
                    // Never build/draw patches past the active camera's FarClip; let the SPOM spherical backend kick in seamlessly right before it!
                    maxPatchRange = Math.Min(desiredRange, maxCamReach);
                    _atmosphere.SpomMinStartMeters = (float)(maxPatchRange * 0.55);
                }
            }

            tree.Look(_eyes, RenderFrameContext.CommandBuffer, maxPatchRange);
            var back = first!.Value.Back;
            if (!_looks.TryGetValue(planet, out var look)) _looks[planet] = look = LookOf(planet.Get<PlanetComponent>(), tree.Ground);
            var place = Matrix4x4.CreateFromQuaternion(System.Numerics.Quaternion.Normalize(back.TurnFloat * frame.TurnFloat));
            foreach (var (mesh, at, _, _) in tree.Visible)
            {
                place.Translation = back.Of(frame.Out(at)).ToFloat();
                _rays.Ground.Add((mesh, place, look));
            }
        }
    }

    /// <summary>Sets the ground of planets that aren't in sight aside, and lets go of it after a while.</summary>
    private void Rest(float deltaTime)
    {
        _time += deltaTime;
        foreach (var gone in _trees.Keys.Where(e => !_planets.Contains(e)).ToList())
        {
            _resting[gone] = (_trees[gone], _time);
            _trees.Remove(gone);
        }
        foreach (var (planet, (tree, since)) in _resting.Where(r => _time - r.Value.Since > KeptFor || !Core.World.IsAlive(r.Key)).ToList())
        {
            tree.Dispose();
            _resting.Remove(planet);
            _looks.Remove(planet);
        }
    }

    /// <summary>What rays see of the ground: for each biome its colour, and then its rain and warmth as terrain.frag has them.</summary>
    private GroundLook LookOf(PlanetComponent planet, PlanetGround ground)
    {
        var rows = new List<Vector4>();
        foreach (var id in planet.BiomeList)
        {
            var biome = Proto.Index(id);
            static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
            rows.Add(new Vector4(Rgb(biome.Color) * 0.6f + Rgb(biome.ColorB) * 0.25f + Rgb(biome.ColorC) * 0.15f, 0f));
            rows.Add(new Vector4(biome.Precipitation, Math.Clamp((biome.Temperature + 150f) / 300f, 0f, 1f), 0f, 0f));
        }
        return new GroundLook(ground.SeaLevelRatio, rows.ToArray());
    }

    private void Dress(Entity planet)
    {
        if (planet.Has<MaterialComponent>()) return;
        AddComponent(planet, new MaterialComponent
        {
            DescriptorSetPrototype = new ProtoId<DescriptorSetPrototype>("terrainMaterial"),
            ResourcePaths =
            [
                "TerrainInstanceSSBO",
                "GlobalBiomeSSBO",
                MaterialLoadSystem.GroundDetailResource,
                MaterialLoadSystem.GroundNormalHeightResource,
                SurfaceInteractionPass.HashBufferResource,
                SurfaceInteractionPass.AtlasTextureResource,
                LocalFluidPass.SeaTextureResource,
                LocalFluidPass.ParamsBufferResource
            ]
        });
        // The textures are loaded when it is set.
        SetComponent(planet, planet.Get<MaterialComponent>());
    }
}
