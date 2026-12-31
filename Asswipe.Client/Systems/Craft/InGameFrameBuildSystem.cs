using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Building;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Craft;

/// <summary>
/// In-game continuous point-to-point vehicle frame builder powered by <c>FrameTubes</c> (frame bundle) or <c>MetalRod</c>.
/// Hold Alt + RMB once to anchor Start Node (snapping to existing <see cref="FrameGraph"/> nodes or ground/hulls),
/// then Alt + RMB again to weld a continuous structural beam and construct real vehicle frames in-world.
/// Press TurnPart (R) while holding Alt to cycle beam cross-section profile (SquareTube / RoundTube / IBeam / AngleBracket / SolidBar).
/// </summary>
public sealed class InGameFrameBuildSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private SurgeryInputSystem _surgery = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58; // right before BuildInputSystem so FrameTubes uses continuous point-to-point beams!

    private const float MaxReach = 5.0f;

    private bool _hasAnchor;
    private Vector3D<double> _anchorWorld;
    private Entity _anchorFrame = Entity.Null;
    private BeamProfile _profile = BeamProfile.SquareTruss;
    private Entity _hint = Entity.Null;
    private string _toast = string.Empty;
    private float _toastTimer;

    public override void Update(float deltaTime)
    {
        if (_toastTimer > 0f) _toastTimer -= deltaTime;

        bool alt = InputActions.IsDown(GameAction.Interact) && !Input.IsGameplayBlockedByUi && !Input.IsMouseCapturedByUi && !_surgery.Busy;
        var player = _clicks.LocalPlayer();
        if (!alt || player == Entity.Null || !player.Has<TransformComponent>() || !ActRules.CanAct(player))
        {
            if (!alt) _hasAnchor = false;
            ShowHint(_toastTimer > 0f ? _toast : null);
            return;
        }

        var hand = HandsSystem.Active(player);
        var held = HandsSystem.Valid(hand) ? HandsSystem.Held(hand) : Entity.Null;
        if (!IsFrameBundle(held))
        {
            _hasAnchor = false;
            ShowHint(_toastTimer > 0f ? _toast : null);
            return;
        }

        if (InputActions.IsPressed(GameAction.TurnPart))
        {
            _profile = (BeamProfile)(((int)_profile + 1) % 5);
            _toast = $"Frame profile: {_profile}";
            _toastTimer = 1.8f;
        }

        if (!EditorViewport.TryMouseRay(out var eye, out var dir))
        {
            ShowHint($"Frame Bundle [{_profile}]: aim at ground or frame node, Alt+RMB to place.");
            return;
        }

        WorldHit hit = default;
        bool hitSurface = Core.WorldQuery != null && Core.WorldQuery.RaycastWorld(eye, dir, MaxReach, out hit);
        Vector3D<double> targetWorld = hitSurface ? eye + (dir * hit.Distance).ToDouble() : eye + (dir * 2.5f).ToDouble();
        var snap = CraftFrameBuilder.FindNearestNode(Core.World, targetWorld);
        if (snap.SnappedToNode) targetWorld = snap.WorldPoint;

        bool rmbPressed = InputActions.IsPressed(GameAction.AimDownSights);
        if (!_hasAnchor)
        {
            if (rmbPressed)
            {
                _hasAnchor = true;
                _anchorWorld = targetWorld;
                _anchorFrame = snap.SnappedToNode ? snap.FrameEntity : Entity.Null;
                _toast = snap.SnappedToNode ? "Frame start snapped to node — Alt+RMB end point." : "Frame start anchored — Alt+RMB end point.";
                _toastTimer = 2.0f;
            }
            string snapTag = snap.SnappedToNode ? " [SNAP NODE]" : "";
            ShowHint($"Frame Bundle [{_profile}]{snapTag}: Alt+RMB anchor start (R profile)");
        }
        else
        {
            double len = (targetWorld - _anchorWorld).Length;
            if (rmbPressed)
            {
                if (CraftFrameBuilder.TryPlaceBeam(Core.World, _anchorWorld, targetWorld, _profile, out var builtFrame, out _, _anchorFrame))
                {
                    ConsumeOneMaterial(player, held);
                    // Chain seamlessly from the newly placed end node so truss-building is fast!
                    _anchorWorld = targetWorld;
                    _anchorFrame = builtFrame;
                    _toast = $"Welded {len:0.00}m {_profile} beam! Alt+RMB next node or release Alt.";
                    _toastTimer = 2.2f;
                }
                else
                {
                    _toast = $"Beam must be {CraftFrameBuilder.MinBeamLength:0.00}m–{CraftFrameBuilder.MaxBeamLength:0.0}m long.";
                    _toastTimer = 1.8f;
                }
            }
            string snapTag = snap.SnappedToNode ? " [SNAP NODE]" : "";
            ShowHint($"Frame [{_profile}] {len:0.00}m{snapTag}: Alt+RMB weld beam (release Alt to finish)");
        }
    }

    private static bool IsFrameBundle(Entity held)
    {
        if (held == Entity.Null || !held.IsAlive()) return false;
        if (held.Has<BuildMaterialComponent>())
        {
            string m = held.Get<BuildMaterialComponent>().Material ?? string.Empty;
            if (m.Equals("FrameTubes", StringComparison.OrdinalIgnoreCase)
                || m.Equals("FrameBundle", StringComparison.OrdinalIgnoreCase)
                || m.Equals("MetalRod", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void ConsumeOneMaterial(Entity player, Entity held)
    {
        if (!held.IsAlive() || !held.Has<BuildMaterialComponent>()) return;
        ref var mat = ref held.Get<BuildMaterialComponent>();
        if (mat.Count > 1)
        {
            mat.Count--;
            return;
        }
        _hands.LetGo(player, held);
        DespawnEntity(held);
        _hasAnchor = false;
    }

    private void ShowHint(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            if (_hint.IsAlive()) Proto.DespawnWidget(_hint);
            _hint = Entity.Null;
            return;
        }
        if (!_hint.IsAlive()) _hint = Proto.SpawnWidget("BuildHint", layer: 6);
        if (_hint.IsAlive() && _hint.Has<WidgetTextComponent>()) _hint.Get<WidgetTextComponent>().Text = text;
    }
}
