using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Physics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Craft;

/// <summary>
/// Links interior <see cref="InteriorViewScreenComponent"/> panels inside hollow armored hulls to exterior
/// <see cref="ExteriorCameraPodComponent"/> pods.
/// - Continuously resolves linked exterior cameras and computes laser rangefinder telemetry.
/// - Alt-clicking an interior viewscreen enters its live 3D Vulkan exterior camera-pod view (with optical magnification,
///   rangefinder, bearing, and reticle overlay) so crew sealed inside armored tanks/fighters/ships can see outside!
/// - Shift+Alt-click cycles camera channels; Esc or Alt-click again returns to the crew interior view.
/// </summary>
public sealed class InteriorViewScreenSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 48;

    private static readonly QueryDescription ScreensQuery = new QueryDescription().WithAll<InteriorViewScreenComponent, TransformComponent>();
    private static readonly QueryDescription PodsQuery = new QueryDescription().WithAll<ExteriorCameraPodComponent, TransformComponent>();
    private static readonly QueryDescription ActiveCamerasQuery = new QueryDescription().WithAll<CameraComponent, TransformComponent>();

    private Entity _activeScreen = Entity.Null;
    private Entity _opticCamera = Entity.Null;
    private Entity _savedPlayerCamera = Entity.Null;
    private Entity _hudLabel = Entity.Null;
    private float _zoomStep = 1.0f;

    public bool IsViewingThroughPod => _activeScreen != Entity.Null && _activeScreen.IsAlive();

    [Event]
    public void OnScreenAltClick(Entity<InteriorViewScreenComponent> ent, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ref var screen = ref ent.Comp;
        ev.Handled = true;

        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);
        if (!ev.Click)
        {
            string camState = ResolveCameraPod(ent.Owner, ref screen) != Entity.Null ? $"[{screen.Channel}]" : "[NO SIGNAL]";
            ev.Result = shift
                ? $"Shift+Alt-click: Cycle camera channel {camState}"
                : $"Alt-click: View through {screen.Label} {camState}";
            return;
        }

        if (shift)
        {
            CycleChannel(ent.Owner, ref screen);
            ev.Result = $"Viewscreen channel -> '{screen.Channel}'.";
            return;
        }

        if (_activeScreen == ent.Owner)
        {
            ExitPodView();
            ev.Result = "Returned to interior view.";
            return;
        }

        var pod = ResolveCameraPod(ent.Owner, ref screen);
        if (pod == Entity.Null)
        {
            ev.Result = $"No exterior camera pod on channel '{screen.Channel}'.";
            return;
        }

        EnterPodView(ent.Owner, pod);
        ev.Result = $"Viewing through exterior camera pod '{screen.Channel}'. Press Esc to exit, [ / ] to zoom.";
    }

    public override void Update(float deltaTime)
    {
        // Keep all interior screens linked & laser-rangefinding for HUD/telemetry consumers
        Core.World.Query(in ScreensQuery, (Entity e, ref InteriorViewScreenComponent scr, ref TransformComponent t) =>
        {
            if (!scr.PowerOn) { scr.LinkedCamera = Entity.Null; return; }
            var pod = ResolveCameraPod(e, ref scr);
            if (pod != Entity.Null && pod.Has<TransformComponent>() && pod.Has<ExteriorCameraPodComponent>())
            {
                var pt = pod.Get<TransformComponent>();
                var pc = pod.Get<ExteriorCameraPodComponent>();
                Vector3 fwd = Vector3.Normalize(Vector3.Transform(pc.ForwardLocal.LengthSquared() > 1e-6f ? pc.ForwardLocal : Vector3.UnitZ,
                    pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity));
                WorldHit hit = default;
                scr.LastRangeMeters = Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(pt.Position + (fwd * 0.25f).ToDouble(), fwd, pc.RangeMeters, out hit)
                    ? hit.Distance
                    : pc.RangeMeters;
            }
        });

        if (_activeScreen == Entity.Null) return;

        if (!_activeScreen.IsAlive() || !_activeScreen.Has<InteriorViewScreenComponent>() || Input.IsKeyPressedRaw(Key.Escape))
        {
            ExitPodView();
            return;
        }

        ref var activeScr = ref _activeScreen.Get<InteriorViewScreenComponent>();
        var activePod = ResolveCameraPod(_activeScreen, ref activeScr);
        if (activePod == Entity.Null || !activePod.IsAlive() || !activePod.Has<TransformComponent>())
        {
            ExitPodView();
            return;
        }

        if (Input.IsKeyPressedRaw(Key.RightBracket) || Input.IsKeyPressedRaw(Key.Equal))
            _zoomStep = Math.Clamp(_zoomStep * 1.5f, 1.0f, 8.0f);
        if (Input.IsKeyPressedRaw(Key.LeftBracket) || Input.IsKeyPressedRaw(Key.Minus))
            _zoomStep = Math.Clamp(_zoomStep / 1.5f, 1.0f, 8.0f);

        SyncOpticCamera(activePod, activeScr);
    }

    private void EnterPodView(Entity screenEnt, Entity podEnt)
    {
        ExitPodView();

        // Remember currently active player camera and deactivate it cleanly
        _savedPlayerCamera = Entity.Null;
        Core.World.Query(in ActiveCamerasQuery, (Entity c, ref CameraComponent cam) =>
        {
            if (cam.IsActive && _savedPlayerCamera == Entity.Null)
            {
                _savedPlayerCamera = c;
                cam.IsActive = false;
            }
        });

        _activeScreen = screenEnt;
        _zoomStep = 1.0f;
        _opticCamera = SpawnEntity();
        AddComponent(_opticCamera, new TransformComponent());
        AddComponent(_opticCamera, new CameraComponent { IsActive = true, FieldOfView = 55f });
        SyncOpticCamera(podEnt, screenEnt.Get<InteriorViewScreenComponent>());
    }

    private void ExitPodView()
    {
        if (_opticCamera.IsAlive()) DespawnEntity(_opticCamera);
        _opticCamera = Entity.Null;
        if (_savedPlayerCamera.IsAlive() && _savedPlayerCamera.Has<CameraComponent>())
            _savedPlayerCamera.Get<CameraComponent>().IsActive = true;
        _savedPlayerCamera = Entity.Null;
        _activeScreen = Entity.Null;
        if (_hudLabel.IsAlive()) Proto.DespawnWidget(_hudLabel);
        _hudLabel = Entity.Null;
    }

    private void SyncOpticCamera(Entity podEnt, in InteriorViewScreenComponent scr)
    {
        if (!_opticCamera.IsAlive()) return;
        var pt = podEnt.Get<TransformComponent>();
        var pc = podEnt.Get<ExteriorCameraPodComponent>();
        var rot = pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity;

        ref var ct = ref _opticCamera.Get<TransformComponent>();
        ct.Position = pt.Position;
        ct.Rotation = rot;
        ct.Scale = Vector3.One;
        ct.WorldMatrix = ct.LocalMatrix;

        float totalMag = MathF.Max(1.0f, pc.Magnification * _zoomStep);
        ref var cam = ref _opticCamera.Get<CameraComponent>();
        cam.IsActive = true;
        cam.FieldOfView = Math.Clamp(pc.FovDeg / totalMag, 6f, 95f);

        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, rot);
        float bearingDeg = (MathF.Atan2(fwd.X, fwd.Z) * (180f / MathF.PI) + 360f) % 360f;
        string reticle = scr.ShowReticle ? "   [+]" : "";
        string hud = $"{scr.Label} ({pc.Channel})  {totalMag:0.0}x  HDG {bearingDeg:000}°  RNG {scr.LastRangeMeters:0}m{reticle}   (Esc: Interior, [/]: Zoom)";
        if (!_hudLabel.IsAlive()) _hudLabel = Proto.SpawnWidget("BuildHint", layer: 6);
        if (_hudLabel.IsAlive() && _hudLabel.Has<WidgetTextComponent>())
            _hudLabel.Get<WidgetTextComponent>().Text = hud;
    }

    private Entity ResolveCameraPod(Entity screenEnt, ref InteriorViewScreenComponent scr)
    {
        if (scr.LinkedCamera != Entity.Null && scr.LinkedCamera.IsAlive() && scr.LinkedCamera.Has<ExteriorCameraPodComponent>()
            && scr.LinkedCamera.Get<ExteriorCameraPodComponent>().Active
            && string.Equals(scr.LinkedCamera.Get<ExteriorCameraPodComponent>().Channel, scr.Channel, StringComparison.OrdinalIgnoreCase))
            return scr.LinkedCamera;

        var screenPos = screenEnt.Has<TransformComponent>() ? screenEnt.Get<TransformComponent>().Position : Vector3D<double>.Zero;
        string targetChannel = scr.Channel;
        Entity best = Entity.Null;
        double bestDistSq = 250.0 * 250.0;

        Core.World.Query(in PodsQuery, (Entity pod, ref ExteriorCameraPodComponent pc, ref TransformComponent pt) =>
        {
            if (!pc.Active) return;
            if (!string.Equals(pc.Channel, targetChannel, StringComparison.OrdinalIgnoreCase)) return;
            double dSq = (pt.Position - screenPos).LengthSquared;
            if (dSq < bestDistSq) { bestDistSq = dSq; best = pod; }
        });

        scr.LinkedCamera = best;
        return best;
    }

    private void CycleChannel(Entity screenEnt, ref InteriorViewScreenComponent scr)
    {
        var channels = new List<string>();
        Core.World.Query(in PodsQuery, (Entity pod, ref ExteriorCameraPodComponent pc) =>
        {
            string podCh = pc.Channel;
            if (pc.Active && !string.IsNullOrWhiteSpace(podCh)
                && !channels.Any(ch => ch.Equals(podCh, StringComparison.OrdinalIgnoreCase)))
                channels.Add(podCh);
        });
        if (channels.Count == 0) return;
        string current = scr.Channel;
        int cur = channels.FindIndex(c => c.Equals(current, StringComparison.OrdinalIgnoreCase));
        scr.Channel = channels[(cur + 1) % channels.Count];
        scr.LinkedCamera = Entity.Null;
        ResolveCameraPod(screenEnt, ref scr);
    }
}
