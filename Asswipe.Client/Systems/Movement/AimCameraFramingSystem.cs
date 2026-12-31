using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Vector3 = System.Numerics.Vector3;

namespace Asswipe.Client.Systems.Movement;

/// <summary>
/// Blends the aim camera between its two framings by <see cref="AimCameraSystem.LaneFraming"/>:
///
/// <list type="bullet">
/// <item><b>Over the shoulder</b> (free roam, tank controls): the pose CharacterRigSystem gave the rig camera this frame.</item>
/// <item><b>Side view</b> (lanes): far out to the side of the track, looking across it at the player with a little lead
/// the way they face, so the lane reads like a 2D side-scroller.</item>
/// </list>
///
/// Position eases between the two along a raised arc (so the swing clears the player's head instead of passing
/// through the body), rotation slerps, and the field of view eases to <see cref="SideFieldOfView"/>; the side pose itself
/// follows the player with light smoothing. Entering or leaving a lane zone therefore never snaps.
///
/// Runs at PostPhysics / -9: after CharacterRigSystem (-10) posed the rig camera, before CameraSystem builds the view.
/// </summary>
public sealed class AimCameraFramingSystem : EntitySystem
{
    [Dependency] private AimCameraSystem _aim = default!;
    [Dependency] private CombatMovementSystem _movement = default!;
    [Dependency] private LaneTrackSystem _lanes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -9;

    /// <summary>Side view: distance out from the track (m), eye height (m), look-at height (m), look-ahead (m).</summary>
    public float SideDistance = 8.5f, SideHeight = 2.3f, LookHeight = 1.2f, Lead = 0.8f;
    public float SideFieldOfView = 48f;
    /// <summary>How high the swing arcs above the straight line between the two framings, at the middle (m).</summary>
    public float ArcHeight = 0.9f;
    /// <summary>Side-view follow smoothing (1/s).</summary>
    public float Smoothing = 9f;

    private Vector3D<double>? _sideEye;
    private Vector3D<double> _sideLook;
    // The shoulder pose from the last frame before lane mode, relative to the player: on a lane the look is taken over by
    // the cursor (often turning it right round), so the swing out starts from where the camera was, carried with the player.
    private Vector3 _shoulderOffset;
    private Quaternion _shoulderRot = Quaternion.Identity;
    private bool _haveShoulder;

    /// <summary>Last frame's poses (tests, debug): the shoulder camera, the side camera, and what was shown.</summary>
    public Vector3D<double> LastShoulderEye, LastSideEye, LastEye;

    public override void Update(float deltaTime)
    {
        if (!_aim.Active || !SkeletonHierarchy.IsAlive(_aim.Player)) { _sideEye = null; return; }
        Entity player = _aim.Player;
        var rig = player.Get<CharacterRigComponent>();
        if (!SkeletonHierarchy.IsAlive(rig.Camera)) return;
        ref var ct = ref rig.Camera.Get<TransformComponent>();
        var otsEye = ct.Position;
        Quaternion otsRot = ct.Rotation;
        var body = player.Get<TransformComponent>();
        var bodyPos = body.Position;
        if (!_aim.LaneMode || !_haveShoulder)
        {
            if (!_aim.LaneMode) { _shoulderOffset = (otsEye - bodyPos).ToFloat(); _shoulderRot = otsRot; _haveShoulder = true; }
        }
        else
        {
            otsEye = bodyPos + _shoulderOffset.ToDouble();
            otsRot = _shoulderRot;
        }
        LastShoulderEye = LastEye = otsEye;

        float s = _aim.LaneFraming;
        if (s <= 1e-4f || !_lanes.TryGetTrackFrame(body.Position, out var frame, out _)) { _sideEye = null; return; }

        var move = player.Get<CombatMovementComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, body.Rotation);
        var look = bodyPos + (up * LookHeight + frame.Along * (move.Facing * Lead)).ToDouble();
        var eye = look + (frame.Across * SideDistance + up * (SideHeight - LookHeight)).ToDouble();

        float k = 1f - MathF.Exp(-Smoothing * MathF.Max(0f, deltaTime));
        if (_sideEye is not { } prev || (prev - eye).LengthSquared > 400) { _sideEye = eye; _sideLook = look; }
        else { _sideEye = prev + (eye - prev) * k; _sideLook += (look - _sideLook) * k; }
        var sideEye = _sideEye.Value;
        LastSideEye = sideEye;

        Quaternion sideRot = LookRotation((_sideLook - sideEye).ToFloat(), up);
        var shown = Vector3D.Lerp(otsEye, sideEye, s) + (up * (ArcHeight * MathF.Sin(MathF.PI * s))).ToDouble();
        Quaternion rot = Quaternion.Normalize(Quaternion.Slerp(otsRot, sideRot, s));
        LastEye = shown;

        ct.Position = shown;
        ct.Rotation = rot;
        ct.WorldMatrix = ct.LocalMatrix;
        if (rig.Camera.Has<CameraComponent>())
        {
            ref var cam = ref rig.Camera.Get<CameraComponent>();
            cam.FieldOfView += (SideFieldOfView - cam.FieldOfView) * s;
        }
    }

    /// <summary>Rotation of a camera (which looks down its -Z) looking along <paramref name="forward"/>.</summary>
    public static Quaternion LookRotation(Vector3 forward, Vector3 up)
    {
        Vector3 f = Vector3.Normalize(forward);
        Vector3 right = Vector3.Cross(f, up);
        if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
        right = Vector3.Normalize(right);
        Vector3 camUp = Vector3.Cross(right, f);
        var m = new Matrix4x4(right.X, right.Y, right.Z, 0, camUp.X, camUp.Y, camUp.Z, 0, -f.X, -f.Y, -f.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }
}
