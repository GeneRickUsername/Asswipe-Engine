using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Physics;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Shared 3D stage for the editor screens (Skeleton Collider Editor, Armor Editor): an isolated preview of one entity
/// prototype at <see cref="Origin"/>, an orbit camera (RMB orbit, MMB pan, wheel zoom) that parks the game's cameras while
/// open, projection/unprojection helpers, and a pool of screen-space dot widgets for drawing wire overlays (collider
/// outlines, armor plates, bone joints) on top of the 3D view.
/// </summary>
public sealed class EditorViewport
{
    private readonly EntitySystem _owner;
    private readonly PrototypeManager _proto;
    private readonly string _dotWidget;

    /// <summary>Stage position (see <see cref="PlaceStage"/>).</summary>
    public Vector3D<double> Origin { get; private set; }
    public Entity Preview { get; private set; } = Entity.Null;
    public string PreviewPrototype { get; private set; } = string.Empty;
    public Entity Camera { get; private set; } = Entity.Null;
    /// <summary>The editor's key light (<see cref="EditorSun"/>), alive while the camera is.</summary>
    public Entity Sun => _sun;
    private Entity _sun = Entity.Null;
    /// <summary>The previewed prototype's own IK chains (cleared on the preview; editors re-add the ones they drive).</summary>
    public List<FabrikChainSpec> AuthoredChains { get; private set; } = new();

    private readonly List<Entity> _suspendedCameras = new();

    public float Yaw, Pitch = 0.15f, Distance = 3.2f;
    public Vector3D<double> PreciseFocus = new(0, 1, 0);
    public Vector3 FocusOffset { get => PreciseFocus.ToFloat(); set => PreciseFocus = value.ToDouble(); }
    /// <summary>Furthest zoom (m). The Map Editor raises it to frame whole levels.</summary>
    public float MaxDistance = 40f;

    /// <summary>What is up in the view: the turn from +Y to it. On the far side of a planet up isn't +Y.</summary>
    public Quaternion Upright = Quaternion.Identity;

    /// <summary>How far (0 to 1) the view is turned to look straight down, whatever <see cref="Pitch"/> says. The Map Editor does so over a whole planet.</summary>
    public float TopDown;

    /// <summary>Moves the eye out of whatever it may not be in, such as the ground.</summary>
    public Func<Vector3D<double>, Vector3D<double>>? KeepEye;

    private const float Overhead = 1.5533f; // 89 degrees: straight down there is no up
    private const float NearShare = 0.001f, FarShare = 20f, NearClip = 0.05f, FarClip = 25_000f;
    /// <summary>How many radii away a framed ball fits the editors' 45 degree view, with room for the panel.</summary>
    private const float FrameDistance = 3.4f;
    private const float OrbitSensitivity = 0.008f;
    private const float PanSensitivity = 0.0015f;

    public EditorViewport(EntitySystem owner, PrototypeManager proto, Vector3D<double> origin, string dotWidget)
    {
        _owner = owner;
        _proto = proto;
        Origin = origin;
        _dotWidget = dotWidget;
    }

    /// <summary>
    /// Puts the stage straight above the nearest planet's centre (clear of its terrain), so planet gravity points exactly
    /// down -Y there and physics tests (ragdoll drops) fall onto a level floor. Without a planet the default origin stays.
    /// </summary>
    public void PlaceStage(Vector3D<double> fallback)
    {
        Origin = fallback;
        double best = double.MaxValue;
        var query = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();
        _owner.Core.World.Query(in query, (ref PlanetComponent planet, ref TransformComponent transform) =>
        {
            var center = transform.WorldMatrix.GetTranslation();
            if (center.LengthSquared < 1e-6) center = transform.Position;
            double d = (center - fallback).Length;
            if (d >= best) return;
            best = d;
            Origin = center + new Vector3D<double>(0, planet.Radius + planet.MaxElevationInMeters + 2000.0, 0);
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Camera
    // ---------------------------------------------------------------------------------------------------------

    public void EnsureCamera()
    {
        if (SkeletonHierarchy.IsAlive(Camera)) return;

        _suspendedCameras.Clear();
        var query = new QueryDescription().WithAll<CameraComponent>();
        _owner.Core.World.Query(in query, (Entity entity, ref CameraComponent camera) =>
        {
            if (!camera.IsActive) return;
            camera.IsActive = false;
            _suspendedCameras.Add(entity);
        });

        if (!_sun.IsAlive()) _sun = EditorSun.Spawn(_owner, _proto);
        Camera = _owner.SpawnEntity();
        _owner.AddComponent(Camera, new TransformComponent());
        _owner.AddComponent(Camera, new CameraComponent { FieldOfView = 45f, NearClip = NearClip, FarClip = FarClip, IsActive = true });
        Yaw = 0f;
        Pitch = 0.15f;
        Distance = 3.2f;
        FocusOffset = new Vector3(0f, 1.0f, 0f);
    }

    /// <summary>Despawns preview + camera and gives the game its cameras back. Dot widgets died with the screen.</summary>
    public void Close()
    {
        DespawnPreview();
        if (SkeletonHierarchy.IsAlive(Camera)) _owner.DespawnEntity(Camera);
        Camera = Entity.Null;
        EditorSun.Despawn(_owner, ref _sun);
        foreach (var camera in _suspendedCameras)
            if (SkeletonHierarchy.IsAlive(camera) && camera.Has<CameraComponent>())
                camera.Get<CameraComponent>().IsActive = true;
        _suspendedCameras.Clear();
    }

    public Vector3D<double> Focus =>
        (SkeletonHierarchy.IsAlive(Preview) ? PoseAuthoring.GetRigFrame(Preview).Origin : Origin) + PreciseFocus;

    /// <summary>The screen whose panels what is looked at should stay clear of. Null: it is in the middle of the window.</summary>
    public Entity Screen = Entity.Null;

    /// <summary>
    /// How far right (m) the camera's target has to be to show in the middle of what the panels of <paramref name="screen"/> leave free,
    /// from <paramref name="distance"/> with a lens of <paramref name="lens"/> degrees.
    /// </summary>
    public static float Aside(Entity screen, float distance, float lens)
    {
        var window = Input.FramebufferSize;
        if (!screen.IsAlive() || !screen.Has<WidgetComponent>() || window.X <= 0 || window.Y <= 0) return 0f;
        float left = 0f, right = window.X;
        foreach (var panel in screen.Get<WidgetComponent>().Children)
        {
            if (!WidgetTree.IsVisible(panel) || !panel.Has<WidgetPanelComponent>() || !panel.Has<WidgetLayoutComponent>()) continue;
            var rect = panel.Get<WidgetRectComponent>();
            var (from, to) = (rect.ComputedPosition, rect.ComputedPosition + rect.ComputedSize);
            // One that is only along the top or the bottom leaves the middle free.
            if (from.Y > window.Y * 0.5f || to.Y < window.Y * 0.35f) continue;
            if (from.X + to.X < window.X) left = MathF.Max(left, to.X);
            else right = MathF.Min(right, from.X);
        }
        if (right - left < window.X * LeastFree) return 0f;
        float pixels = ((left + right) - window.X) * 0.5f;
        return pixels * 2f * distance * MathF.Tan(lens * MathF.PI / 360f) / window.Y;
    }

    /// <summary>With less than this share of the window free the view stays as it is.</summary>
    private const float LeastFree = 0.15f;

    public void UpdateCamera(bool blockMouse = false)
    {
        if (!SkeletonHierarchy.IsAlive(Camera)) return;

        bool captured = blockMouse || Input.IsMouseCapturedByUi;
        Vector2 delta = Input.MouseDelta;

        if (!captured && InputActions.IsDownInEditor(GameAction.EditorOrbit))
        {
            Yaw -= delta.X * OrbitSensitivity;
            Pitch = Math.Clamp(Pitch + delta.Y * OrbitSensitivity, -1.45f, 1.45f);
        }

        if (!captured && InputActions.IsDownInEditor(GameAction.EditorPan))
        {
            Basis(out _, out Vector3 right, out Vector3 up);
            PreciseFocus += ((-right * delta.X + up * delta.Y) * (PanSensitivity * Distance)).ToDouble();
        }

        if (!captured && MathF.Abs(Input.ScrollDelta.Y) > 0.0001f)
            Distance = Math.Clamp(Distance * MathF.Exp(-Input.ScrollDelta.Y * 0.14f), 0.3f, MaxDistance);

        Pose(out var eye, out Vector3 forward, out Vector3 r, out Vector3 u);
        var look = new Matrix4x4(r.X, r.Y, r.Z, 0, u.X, u.Y, u.Z, 0, -forward.X, -forward.Y, -forward.Z, 0, 0, 0, 0, 1);

        ref var transform = ref Camera.Get<TransformComponent>();
        transform.Position = eye;
        transform.Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(look));
        transform.Scale = Vector3.One;
        transform.WorldMatrix = transform.LocalMatrix;
        // Zoomed out over a planet the near things don't matter and the far ones do.
        ref var lens = ref Camera.Get<CameraComponent>();
        (lens.NearClip, lens.FarClip) = (MathF.Max(NearClip, Distance * NearShare), MathF.Max(FarClip, Distance * FarShare));
        EditorSun.Follow(_sun, transform.Rotation);
    }

    /// <summary>Where the camera is and how it looks with the view as it is set now, before <see cref="UpdateCamera"/> puts it there.</summary>
    public void Pose(out Vector3D<double> eye, out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        Basis(out forward, out right, out up);
        float aside = Camera.IsAlive() ? Aside(Screen, Distance, Camera.Get<CameraComponent>().FieldOfView) : 0f;
        eye = Focus - (forward * Distance + right * aside).ToDouble();
        if (KeepEye != null) eye = KeepEye(eye);
    }

    public void Basis(out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        float pitch = Pitch + (Overhead - Pitch) * TopDown, cosPitch = MathF.Cos(pitch);
        Vector3 offset = new(cosPitch * MathF.Sin(Yaw), MathF.Sin(pitch), cosPitch * MathF.Cos(Yaw));
        forward = Vector3.Normalize(-offset);
        right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        up = Vector3.Cross(right, forward);
        if (Upright.IsIdentity) return;
        (forward, right, up) = (Vector3.Transform(forward, Upright), Vector3.Transform(right, Upright), Vector3.Transform(up, Upright));
    }

    /// <summary>Looks at <paramref name="center"/> (from the preview's origin) from where a ball of <paramref name="radius"/> (m) around it fills the view.</summary>
    public void Frame(Vector3 center, float radius)
    {
        FocusOffset = center;
        Distance = Math.Clamp(radius * FrameDistance, 0.3f, MaxDistance);
    }

    /// <summary>Moves the view and what it looks at.</summary>
    public void Fly(Vector3 way) => PreciseFocus += way.ToDouble();

    /// <summary>Turns the view where it is, instead of around what it looks at.</summary>
    public void Look(Vector2 delta)
    {
        Basis(out Vector3 before, out _, out _);
        Yaw -= delta.X * OrbitSensitivity * 0.5f;
        Pitch = Math.Clamp(Pitch + delta.Y * OrbitSensitivity * 0.5f, -1.45f, 1.45f);
        Basis(out Vector3 after, out _, out _);
        PreciseFocus += (after - before).ToDouble() * Distance;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Preview entity
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Spawns <paramref name="id"/> on the stage facing +Z with gameplay drivers (locomotion, sneak, fight, combat movement)
    /// stripped, so only its rest pose (plus whatever the editor adds) shows.
    /// </summary>
    public bool LoadPreview(string id, out string error)
    {
        error = string.Empty;
        if (!_proto.HasEntityPrototype(id)) { error = $"Unknown entity prototype '{id}'."; return false; }

        DespawnPreview();
        Entity spawned = SpawnStripped(id, Origin, Quaternion.Identity, out var chains);
        if (!SkeletonHierarchy.IsAlive(spawned)) { error = $"Could not spawn '{id}'."; return false; }

        Preview = spawned;
        PreviewPrototype = id;
        AuthoredChains = chains;
        return true;
    }

    /// <summary>
    /// Spawns <paramref name="id"/> at <paramref name="position"/> with gameplay drivers (locomotion, sneak, fight, combat
    /// movement, player control) stripped and its IK chains cleared (returned in <paramref name="chains"/>), so only its rest
    /// pose plus whatever the editor layers on shows. Editors that stage several characters (the Pose Graph) use this
    /// directly; the caller owns and despawns the entity. <see cref="Entity.Null"/> if it could not be spawned.
    /// </summary>
    public Entity SpawnStripped(string id, Vector3D<double> position, Quaternion rotation, out List<FabrikChainSpec> chains)
    {
        chains = new List<FabrikChainSpec>();
        if (!_proto.HasEntityPrototype(id)) return Entity.Null;
        Entity e = _proto.SpawnFromPrototype(id);
        if (!SkeletonHierarchy.IsAlive(e)) return Entity.Null;

        var transform = e.Has<TransformComponent>() ? e.Get<TransformComponent>() : new TransformComponent();
        transform.Position = position;
        transform.Rotation = rotation;
        if (e.Has<TransformComponent>()) e.Get<TransformComponent>() = transform;
        else _owner.AddComponent(e, transform);
        if (!e.Has<TransformDirtyComponent>()) _owner.AddComponent(e, new TransformDirtyComponent());

        if (e.Has<ProceduralLocomotionComponent>()) _owner.RemoveComponent<ProceduralLocomotionComponent>(e);
        if (e.Has<AnimationSneakComponent>()) _owner.RemoveComponent<AnimationSneakComponent>(e);
        if (e.Has<AnimationFightComponent>()) _owner.RemoveComponent<AnimationFightComponent>(e);
        if (e.Has<SecondaryMotionComponent>()) _owner.RemoveComponent<SecondaryMotionComponent>(e);
        if (e.Has<PlayerComponent>()) _owner.RemoveComponent<PlayerComponent>(e);
        if (e.Has<CombatMovementComponent>())
            _owner.RemoveComponent<CombatMovementComponent>(e);
        if (e.Has<FabrikChainSourceComponent>())
        {
            ref var source = ref e.Get<FabrikChainSourceComponent>();
            if (source.Chains != null) chains.AddRange(source.Chains);
            source.Chains = new List<FabrikChainSpec>();
        }
        // The marker makes AnimationEvaluationSystem re-seed the rest pose every frame (ragdoll motor targets, and the
        // preview stands back up after a physics test).
        if (!e.Has<AnimatedRigComponent>()) _owner.AddComponent(e, new AnimatedRigComponent());
        return e;
    }

    public void DespawnPreview()
    {
        if (SkeletonHierarchy.IsAlive(Preview)) _owner.DespawnEntity(Preview);
        Preview = Entity.Null;
    }

    /// <summary>Entity prototypes with a mesh (the editors' prototype pickers).</summary>
    public List<string> MeshPrototypeIds()
    {
        var ids = new List<string>();
        foreach (var id in _proto.EntityPrototypeIds)
        {
            var proto = _proto.TryGetEntityPrototype(id);
            if (proto != null && proto.Components.Keys.Any(k => string.Equals(k, "LoadMesh", StringComparison.OrdinalIgnoreCase)))
                ids.Add(id);
        }
        ids.Sort(StringComparer.OrdinalIgnoreCase);
        return ids;
    }

    /// <summary>The ragdoll profile named by a prototype's <c>Ragdoll</c> component, if any.</summary>
    public string? PrototypeRagdollProfile(string id) => PrototypeComponentField(id, "Ragdoll", "profile");

    /// <summary>A scalar field of a component in an entity prototype's YAML (parents merged), or null.</summary>
    public string? PrototypeComponentField(string id, string component, string field)
    {
        var proto = _proto.TryGetEntityPrototype(id);
        if (proto == null) return null;
        foreach (var (key, fields) in proto.Components)
        {
            if (!string.Equals(key, component, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (name, value) in fields)
                if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase)) return value?.ToString();
        }
        return null;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Projection
    // ---------------------------------------------------------------------------------------------------------

    public static bool TryProject(Vector3D<double> world, out Vector2 screen, float margin = 1.2f)
    {
        screen = default;
        Vector2 viewport = new(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        if (viewport.X <= 0 || viewport.Y <= 0) return false;

        Vector4 clip = Vector4.Transform(new Vector4((world - RenderFrameContext.Eye).ToFloat(), 1f), RenderFrameContext.ViewProjectionFrom(RenderFrameContext.Eye));
        if (clip.W <= 1e-4f || !float.IsFinite(clip.W)) return false;

        float x = clip.X / clip.W, y = clip.Y / clip.W;
        if (MathF.Abs(x) > margin || MathF.Abs(y) > margin) return false;

        screen = new Vector2((x + 1f) * 0.5f * viewport.X, (y + 1f) * 0.5f * viewport.Y);
        return true;
    }

    public static bool TryMouseRay(out Vector3D<double> origin, out Vector3 direction) => TryRay(Input.MousePosition, out origin, out direction);

    /// <summary>The ray through a pixel.</summary>
    public static bool TryRay(Vector2 pixel, out Vector3D<double> origin, out Vector3 direction)
    {
        origin = default;
        direction = default;
        var size = Input.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0 || !Matrix4x4.Invert(RenderFrameContext.ViewProjectionFrom(RenderFrameContext.Eye), out var inverse))
            return false;

        float x = 2f * pixel.X / size.X - 1f;
        float y = 2f * pixel.Y / size.Y - 1f;
        // Reversed Z. Two finite depths avoid losing the far point at astronomical scales.
        Vector4 near = Vector4.Transform(new Vector4(x, y, 1f, 1f), inverse);
        Vector4 far = Vector4.Transform(new Vector4(x, y, 0.5f, 1f), inverse);
        if (near.W == 0f || far.W == 0f) return false;

        Vector3 n = new Vector3(near.X, near.Y, near.Z) / near.W;
        Vector3 f = new Vector3(far.X, far.Y, far.Z) / far.W;
        Vector3 d = f - n;
        if (d.LengthSquared() < 1e-12f || !float.IsFinite(d.X)) return false;

        origin = RenderFrameContext.Eye + n.ToDouble();
        direction = Vector3.Normalize(d);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Line overlay
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>The pen the overlay draws with: plain screen-space lines and dots on top of the 3D view.</summary>
    public OverlayPen Pen { get; } = new();

    private Entity _penCanvas = Entity.Null;

    /// <summary>Starts a frame of overlay drawing on <paramref name="canvas"/> (usually the screen's full-screen "Overlay" widget).</summary>
    public void BeginDots(Entity canvas)
    {
        _penCanvas = canvas;
        Pen.Begin(_owner, canvas);
    }

    private bool Ready(Entity parent)
    {
        if (_penCanvas == parent && Pen.Canvas == parent) return true;
        if (!parent.IsAlive()) return false;
        BeginDots(parent);
        return true;
    }

    /// <summary>A point marker at a world position.</summary>
    public void Dot(Entity parent, Vector3D<double> world, Vector4 color, float size = 4f)
    {
        if (Ready(parent)) Pen.Point(world, color, size);
    }

    /// <summary>A world-space segment, drawn as a line.</summary>
    public void Line(Entity parent, Vector3D<double> a, Vector3D<double> b, Vector4 color, int segments, float size = 3f)
    {
        if (Ready(parent)) Pen.Line(a, b, color, LineWidth(size));
    }

    /// <summary>Old dot sizes (3-5 px) map to line widths of about 2-3 px.</summary>
    public static float LineWidth(float dotSize) => Math.Clamp(dotSize * 0.6f, 1.5f, 4f);

    /// <summary>A circle (or arc) of <paramref name="radius"/> around <paramref name="center"/> in the plane spanned by u/v.</summary>
    public void Circle(Entity parent, Vector3D<double> center, Vector3 u, Vector3 v, float radius, Vector4 color, int points, float size = 3f, float arcStart = 0f, float arc = MathF.Tau)
    {
        if (Ready(parent)) Pen.Circle(center, u, v, radius, color, Math.Max(8, points * 2), LineWidth(size), arcStart, arc);
    }

    /// <summary>Outline of a bone collider (rings, edges or great circles depending on the shape).</summary>
    public void Collider(Entity parent, BoneColliderDefinition def, in ColliderPose pose, Vector4 color, bool detailed)
    {
        Vector3 ax = Vector3.Transform(Vector3.UnitX, pose.Rotation);
        Vector3 ay = Vector3.Transform(Vector3.UnitY, pose.Rotation);
        Vector3 az = Vector3.Transform(Vector3.UnitZ, pose.Rotation);
        float r = Asswipe.Shared.Physics.BoneColliderMath.ScaledRadius(def);
        float size = detailed ? 4f : 3f;
        int ring = detailed ? 16 : 10;

        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere:
                Circle(parent, pose.Center, ax, az, r, color, ring, size);
                Circle(parent, pose.Center, ax, ay, r, color, ring, size);
                if (detailed) Circle(parent, pose.Center, ay, az, r, color, ring, size);
                break;

            case ColliderShapeKind.Box:
            {
                Vector3 h = Asswipe.Shared.Physics.BoneColliderMath.ScaledSize(def) * 0.5f;
                for (int i = 0; i < 4; i++)
                {
                    float sx = (i & 1) == 0 ? -1 : 1, sz = (i & 2) == 0 ? -1 : 1;
                    Vector3 corner = ax * (sx * h.X) + az * (sz * h.Z);
                    Line(parent, pose.Center + (corner - ay * h.Y).ToDouble(), pose.Center + (corner + ay * h.Y).ToDouble(), color, 1, size);
                }
                foreach (float sy in new[] { -1f, 1f })
                {
                    Vector3 baseY = ay * (sy * h.Y);
                    foreach (float sx in new[] { -1f, 1f })
                        Line(parent, pose.Center + (baseY + ax * (sx * h.X) - az * h.Z).ToDouble(), pose.Center + (baseY + ax * (sx * h.X) + az * h.Z).ToDouble(), color, 1, size);
                    foreach (float sz in new[] { -1f, 1f })
                        Line(parent, pose.Center + (baseY - ax * h.X + az * (sz * h.Z)).ToDouble(), pose.Center + (baseY + ax * h.X + az * (sz * h.Z)).ToDouble(), color, 1, size);
                }
                break;
            }

            default: // capsule, cylinder
            {
                float half = Asswipe.Shared.Physics.BoneColliderMath.ScaledLength(def) * 0.5f;
                var top = pose.Center + (ay * half).ToDouble();
                var bottom = pose.Center - (ay * half).ToDouble();
                Circle(parent, top, ax, az, r, color, ring, size);
                Circle(parent, bottom, ax, az, r, color, ring, size);
                foreach (var side in new[] { ax, -ax, az, -az })
                    Line(parent, bottom + (side * r).ToDouble(), top + (side * r).ToDouble(), color, 1, size);
                if (def.Shape == ColliderShapeKind.Capsule)
                {
                    int cap = detailed ? 6 : 3;
                    Circle(parent, top, ax, ay, r, color, cap * 2, size, 0f, MathF.PI);
                    Circle(parent, top, az, ay, r, color, cap * 2, size, 0f, MathF.PI);
                    Circle(parent, bottom, ax, -ay, r, color, cap * 2, size, 0f, MathF.PI);
                    Circle(parent, bottom, az, -ay, r, color, cap * 2, size, 0f, MathF.PI);
                }
                break;
            }
        }
    }

    /// <summary>Ends the frame's overlay (the canvas is refilled every frame, so there is nothing to hide).</summary>
    public void EndDots() => _penCanvas = Entity.Null;
}
