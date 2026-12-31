using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons.InternalSim;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Live in-game Green Hologram X-Ray Cutaway overlay for inspecting firearm internals in real time.
/// Press <c>H</c> (or run console command <c>xray</c>) to turn outer weapon casing slots (frame/slide/grips)
/// into a translucent glowing green hologram (<see cref="SurfaceMaterial.Glass"/>, IOR = 1.0, Glow = 1.25)
/// while keeping internal parts solid AND staging procedural GPU helical springs (<see cref="SpringRenderPass"/>)
/// only for visible firearms within inspect range (zero GPU cost when X-ray is off).
/// Runs at PostPhysics / 46 (immediately after <see cref="WeaponRigSystem"/>).
/// </summary>
public sealed class FirearmXraySystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private WidgetInteractionSystem _ui = default!;
    [Dependency] private SpringRenderPass _springs = default!;
    [Dependency] private WeaponRigSystem _weaponRig = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 46;

    private static readonly QueryDescription WeaponModels = new QueryDescription().WithAll<WeaponModelComponent>();

    // Neutral clear smoke-glass shell so outer frame/slide stays readable WITHOUT tinting internals green!
    public static readonly MaterialSlot GhostOuterShell = new(
        SurfaceMaterial.Glass,
        new Vector3(0.45f, 0.52f, 0.58f),
        new Vector3(0.32f, 0.38f, 0.44f),
        new Vector3(0.62f, 0.68f, 0.74f))
    {
        Glow = 0.04f,
        Ior = 1.0f
    };

    public static readonly MaterialSlot GhostGripShell = new(
        SurfaceMaterial.Glass,
        new Vector3(0.38f, 0.42f, 0.46f),
        new Vector3(0.28f, 0.32f, 0.36f),
        new Vector3(0.50f, 0.54f, 0.58f))
    {
        Glow = 0.03f,
        Ior = 1.0f
    };

    // High-contrast solid metallic materials for internal working parts (hammer, trigger, bolt, sear, barrel, mag)
    public static readonly MaterialSlot SolidInternalSteel = new(
        SurfaceMaterial.Metal,
        new Vector3(0.72f, 0.76f, 0.82f),
        new Vector3(0.56f, 0.60f, 0.66f),
        new Vector3(0.86f, 0.90f, 0.95f))
    {
        Glow = 0.12f
    };

    public static readonly MaterialSlot SolidInternalAccent = new(
        SurfaceMaterial.Metal,
        new Vector3(0.92f, 0.56f, 0.22f),
        new Vector3(0.76f, 0.44f, 0.16f),
        new Vector3(0.98f, 0.68f, 0.32f))
    {
        Glow = 0.15f
    };

    private sealed class SpringSpec
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("bone_start")] public string BoneStart { get; set; } = "frame";
        [JsonPropertyName("bone_end")] public string BoneEnd { get; set; } = "frame";
        [JsonPropertyName("start_m")] public float[] StartM { get; set; } = [0f, 0f, 0f];
        [JsonPropertyName("end_m")] public float[] EndM { get; set; } = [0f, 0f, 0f];
        [JsonPropertyName("coil_radius_m")] public float CoilRadiusM { get; set; } = 0.004f;
        [JsonPropertyName("wire_radius_m")] public float WireRadiusM { get; set; } = 0.0005f;
        [JsonPropertyName("turns")] public float Turns { get; set; } = 12f;
        [JsonPropertyName("color")] public float[] Color { get; set; } = [0.76f, 0.62f, 0.22f];
        [JsonPropertyName("oval_aspect")] public float OvalAspect { get; set; } = 1f;
    }

    private readonly Dictionary<Entity, List<MaterialSlot>> _savedSlots = new();
    private readonly List<Entity> _scratch = new();
    private readonly GpuSpring[] _springBuf = new GpuSpring[SpringRenderPass.MaxSpringsPerFrame];
    private SpringSpec[]? _m1911Springs;
    private SpringSpec[]? _m16Springs;
    private bool _springsLoaded;

    /// <summary>Optional live custom springs staged by the Arms Workshop (rendered even without a skeletal WeaponModelComponent).</summary>
    public (Vector3D<double> Origin, Quaternion Rotation, IReadOnlyList<WeaponProceduralSpring> Springs, WeaponMechanism? Mech, MechanismState? State)? WorkshopSprings;

    /// <summary>Optional live 2D multi-plane internal physics solver staged by the Arms Workshop (renders every Spring2D live via GPU SpringRenderPass!).</summary>
    public (Vector3D<double> Origin, Quaternion Rotation, InternalSimSolver Solver)? WorkshopSolver;

    public bool Enabled { get; set; }

    public override void RegisterSystem()
    {
        _console.Commands.Register("xray", "xray [on|off]", "Toggle live green-hologram cutaway overlay on firearms (shows internal mechanisms & GPU springs).", ctx =>
        {
            if (ctx.Args.Length > 0)
            {
                string arg = ctx.Args[0].ToLowerInvariant();
                if (arg is "on" or "1" or "true") Enabled = true;
                else if (arg is "off" or "0" or "false") Enabled = false;
                else Enabled = !Enabled;
            }
            else Enabled = !Enabled;
            ctx.Success($"Firearm X-Ray hologram cutaway: {(Enabled ? "ON" : "OFF")} (hotkey: H)");
        });
    }

    private void EnsureSpringsLoaded()
    {
        if (_springsLoaded) return;
        _springsLoaded = true;
        _m1911Springs = LoadSpringSpecs("Assets/Models/Weapons/M1911/springs.json");
        _m16Springs = LoadSpringSpecs("Assets/Models/Weapons/M16/springs.json");
    }

    private SpringSpec[]? LoadSpringSpecs(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SpringSpec[]>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            LogWarning($"Failed to load procedural spring specs from '{path}': {ex.Message}");
            return null;
        }
    }

    public override void Update(float deltaTime)
    {
        if (_ui.FocusedWidget == Entity.Null && InputActions.IsPressed(GameAction.ToggleWeaponXray))
            Enabled = !Enabled;

        _scratch.Clear();
        Core.World.Query(in WeaponModels, (Entity e) => _scratch.Add(e));

        int springCount = 0;
        var eye = RenderFrameContext.Eye;
        const double MaxInspectDistSq = 6.0 * 6.0; // Cull internal springs beyond 6 m

        if (Enabled)
        {
            EnsureSpringsLoaded();
            foreach (var e in _scratch)
            {
                if (!SkeletonHierarchy.IsAlive(e)) continue;
                if (!e.Has<MaterialComponent>())
                    AddComponent(e, new MaterialComponent { Slots = [GhostOuterShell, SolidInternalSteel, GhostGripShell, SolidInternalAccent] });
                ref var mat = ref e.Get<MaterialComponent>();
                if (mat.Slots == null || mat.Slots.Count == 0)
                    mat.Slots = [GhostOuterShell, SolidInternalSteel, GhostGripShell, SolidInternalAccent];

                if (!_savedSlots.ContainsKey(e))
                    _savedSlots[e] = new List<MaterialSlot>(mat.Slots);

                // ONLY outer casing slot 0 (frame/receiver/slide shell) turns into see-through ghost glass!
                // Every internal slot (1 = bolt/barrel/hammer/trigger, 2 = grip/furniture/internal housing, 3+ = sears/springs/pins)
                // stays 100% SOLID colored so receiver internals NEVER turn translucent or wash out!
                mat.Slots[0] = GhostOuterShell;
                if (mat.Slots.Count > 1) mat.Slots[1] = SolidInternalSteel;
                if (mat.Slots.Count > 2)
                {
                    var orig2 = _savedSlots[e].Count > 2 ? _savedSlots[e][2] : SolidInternalSteel;
                    mat.Slots[2] = orig2.Type == SurfaceMaterial.Glass ? SolidInternalSteel : orig2;
                }
                if (mat.Slots.Count > 3) mat.Slots[3] = SolidInternalAccent;

                // Stage dynamic GPU helical springs for nearby firearms (zero CPU mesh work, zero wire squashing!)
                if (e.Has<TransformComponent>())
                {
                    var wm = e.Get<WeaponModelComponent>();
                    var def = _weaponRig.DefinitionOf(wm);
                    string skel = def?.Skeleton ?? string.Empty;
                    SpringSpec[]? specs = null;
                    if (wm.Weapon.Contains("1911", StringComparison.OrdinalIgnoreCase) ||
                        wm.Weapon.Contains("pistol", StringComparison.OrdinalIgnoreCase) ||
                        skel.Contains("1911", StringComparison.OrdinalIgnoreCase))
                        specs = _m1911Springs;
                    else if (wm.Weapon.Contains("M16", StringComparison.OrdinalIgnoreCase) ||
                             wm.Weapon.Contains("rifle", StringComparison.OrdinalIgnoreCase) ||
                             skel.Contains("m16", StringComparison.OrdinalIgnoreCase))
                        specs = _m16Springs;

                    if (specs is { Length: > 0 })
                    {
                        var worldMat = e.Get<TransformComponent>().WorldMatrix;
                        var worldPos = worldMat.GetTranslation();
                        if ((worldPos - eye).LengthSquared <= MaxInspectDistSq)
                        {
                            // Shift weapon matrix into eye-relative float space for jitter-free precision
                            var relMat = (worldMat * Matrix4X4.CreateTranslation(-eye)).ToFloat();
                            var model = def != null ? _weaponRig.ModelOf(def) : null;
                            var pose = (def != null && model != null)
                                ? _weaponRig.PoseOf(wm.Owner, wm.Item, def, model)
                                : null;

                            foreach (var sp in specs)
                            {
                                if (springCount >= _springBuf.Length) break;
                                var localStart = new Vector3(sp.StartM[0], sp.StartM[1], sp.StartM[2]);
                                var localEnd = new Vector3(sp.EndM[0], sp.EndM[1], sp.EndM[2]);

                                // Apply live bone offset from WeaponPose (e.g. slide recoil / mag follower / firing pin)
                                if (pose != null)
                                {
                                    if (pose.TryGetValue(sp.BoneStart, out var ps)) localStart += ps.Move;
                                    if (pose.TryGetValue(sp.BoneEnd, out var pe)) localEnd += pe.Move;
                                }

                                var p0 = Vector3.Transform(localStart, relMat);
                                var p1 = Vector3.Transform(localEnd, relMat);
                                var col = sp.Color.Length >= 3
                                    ? new Vector4(sp.Color[0], sp.Color[1], sp.Color[2], 1f)
                                    : new Vector4(0.76f, 0.62f, 0.22f, 1f);

                                _springBuf[springCount++] = new GpuSpring
                                {
                                    StartPosAndCoilR = new Vector4(p0, sp.CoilRadiusM),
                                    EndPosAndWireR = new Vector4(p1, sp.WireRadiusM),
                                    Params = new Vector4(sp.Turns, MathF.Max(1f, sp.OvalAspect), 0.15f, 0f),
                                    ColorAndPad = col
                                };
                            }
                        }
                    }

                    // Also render procedural springs defined directly on WeaponDefinitionPrototype.ProceduralSprings!
                    var wdef = _weaponRig.DefinitionOf(wm);
                    if (wdef is { ProceduralSprings.Count: > 0 })
                    {
                        var worldMat = e.Get<TransformComponent>().WorldMatrix;
                        var worldPos = worldMat.GetTranslation();
                        if ((worldPos - eye).LengthSquared <= MaxInspectDistSq)
                        {
                            var relMat = (worldMat * Matrix4X4.CreateTranslation(-eye)).ToFloat();
                            MechanismState? mstate = null;
                            if (_weaponRig.Preview is { } prev && prev.Item == wm.Item) mstate = prev.Weapon.Firearm.Mechanism;
                            else if (SkeletonHierarchy.IsAlive(wm.Owner) && wm.Owner.Has<FirearmComponent>()) mstate = wm.Owner.Get<FirearmComponent>().Mechanism;
                            StageProceduralSprings(wdef.ProceduralSprings, wdef.Mechanism, mstate, relMat, ref springCount);
                        }
                    }
                }
            }
        }
        else if (_savedSlots.Count > 0)
        {
            foreach (var (e, orig) in _savedSlots)
            {
                if (SkeletonHierarchy.IsAlive(e) && e.Has<MaterialComponent>())
                    e.Get<MaterialComponent>().Slots = orig;
            }
            _savedSlots.Clear();
        }

        // Stage custom procedural springs from the Arms Workshop (works on modular/custom receivers too!)
        if (WorkshopSprings is { } ws && ws.Springs.Count > 0)
        {
            var relMat = Matrix4x4.CreateFromQuaternion(ws.Rotation) * Matrix4x4.CreateTranslation((ws.Origin - eye).ToFloat());
            StageProceduralSprings(ws.Springs, ws.Mech, ws.State, relMat, ref springCount);
        }

        // Stage live dynamic Hooke springs directly from the 2D multi-plane InternalSimSolver!
        if (WorkshopSolver is { } wsol && wsol.Solver.Blueprint is { } bp)
        {
            var relMat = Matrix4x4.CreateFromQuaternion(wsol.Rotation) * Matrix4x4.CreateTranslation((wsol.Origin - eye).ToFloat());
            for (int p = 0; p < bp.Planes.Count && p < wsol.Solver.PlaneStates.Length; p++)
            {
                var plane = bp.Planes[p];
                var pst = wsol.Solver.PlaneStates[p];
                for (int s = 0; s < plane.Springs.Count && springCount < _springBuf.Length; s++)
                {
                    var sp = plane.Springs[s];
                    Vector2 wa = InternalSimSolver.ToWorld(pst, pst.SpringBodyA[s], sp.AnchorA);
                    Vector2 wb = InternalSimSolver.ToWorld(pst, pst.SpringBodyB[s], sp.AnchorB);
                    Vector3 l0 = PlaneToWeapon3D(plane.Kind, plane.PlaneOffset, wa);
                    Vector3 l1 = PlaneToWeapon3D(plane.Kind, plane.PlaneOffset, wb);
                    Vector3 p0 = Vector3.Transform(l0, relMat);
                    Vector3 p1 = Vector3.Transform(l1, relMat);
                    _springBuf[springCount++] = new GpuSpring
                    {
                        StartPosAndCoilR = new Vector4(p0, MathF.Max(0.001f, sp.Diameter * 0.5f)),
                        EndPosAndWireR = new Vector4(p1, MathF.Max(0.0002f, sp.WireDiameter * 0.5f)),
                        Params = new Vector4(MathF.Max(2f, sp.Coils), 1f, 0.15f, 0f),
                        ColorAndPad = new Vector4(sp.Color, 1f)
                    };
                }
            }
        }

        // Always stage (0 when X-ray is off -> completely culled with 0 draw calls!)
        _springs.Stage(_springBuf, springCount, eye);

        // Prune despawned weapon entities
        if (_savedSlots.Count > 32)
            foreach (var dead in _savedSlots.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList())
                _savedSlots.Remove(dead);
    }

    private void StageProceduralSprings(
        IReadOnlyList<WeaponProceduralSpring> springs,
        WeaponMechanism? mech,
        MechanismState? state,
        in Matrix4x4 relMat,
        ref int springCount)
    {
        for (int i = 0; i < springs.Count && springCount < _springBuf.Length; i++)
        {
            var sp = springs[i];
            Vector3 axis = sp.Axis.LengthSquared() > 1e-6f ? Vector3.Normalize(sp.Axis) : Vector3.UnitZ;
            float compress = 0f;
            if (mech != null && state != null && !string.IsNullOrEmpty(sp.DrivenBy))
            {
                int idx = mech.IndexOf(sp.DrivenBy);
                if (idx >= 0 && idx < state.X.Length) compress = state.X[idx];
            }
            float liveLen = MathF.Max(sp.Length * 0.22f, sp.Length - compress);
            Vector3 p0 = Vector3.Transform(sp.Start, relMat);
            Vector3 p1 = Vector3.Transform(sp.Start + axis * liveLen, relMat);
            _springBuf[springCount++] = new GpuSpring
            {
                StartPosAndCoilR = new Vector4(p0, MathF.Max(0.001f, sp.Diameter * 0.5f)),
                EndPosAndWireR = new Vector4(p1, MathF.Max(0.0002f, sp.WireDiameter * 0.5f)),
                Params = new Vector4(MathF.Max(2f, sp.Coils), 1f, 0.15f, 0f),
                ColorAndPad = new Vector4(sp.Color, 1f)
            };
        }
    }

    public static Vector3 PlaneToWeapon3D(SimPlaneKind kind, float offset, Vector2 uv) => kind switch
    {
        SimPlaneKind.SideYZ  => new Vector3(offset, uv.Y, uv.X),
        SimPlaneKind.TopXZ   => new Vector3(uv.Y, offset, uv.X),
        SimPlaneKind.FrontXY => new Vector3(uv.X, uv.Y, offset),
        _ => new Vector3(offset, uv.Y, uv.X)
    };
}
