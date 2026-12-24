using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>One rig-local capture sphere. Target height is authored independently of its position.</summary>
public sealed partial class AnimationEditorSystem
{
    private readonly TransformGizmo _strikeGizmo = new() { ShowMove = true, ShowRotate = false, Local = true };
    private bool _strikeEnabled, _movingStrike;
    private Vector3 _strikeCenter = StrikeZones.Point(AttackHeight.Mid);
    private float _strikeRadius = StrikeZones.Radius;
    private AttackHeight _strikeBand = AttackHeight.Mid;
    private Entity _strikeToggle, _strikeMove, _strikeLabel, _radiusInput;
    private Entity _highButton, _midButton, _lowButton;
    private float _radiusShown = -1f;
    private string _strikeText = string.Empty;

    private void AttachStrike(Entity root)
    {
        _strikeToggle = Proto.FindWidget(root, "StrikeToggle");
        _strikeMove = Proto.FindWidget(root, "StrikeMove");
        _strikeLabel = Proto.FindWidget(root, "StrikeLabel");
        _radiusInput = Proto.FindWidget(root, "StrikeRadiusInput");
        _highButton = Proto.FindWidget(root, "StrikeHigh");
        _midButton = Proto.FindWidget(root, "StrikeMid");
        _lowButton = Proto.FindWidget(root, "StrikeLow");
        _radiusShown = -1f;
        _strikeText = string.Empty;
    }

    private void LoadStrike(PoseStrike? strike)
    {
        _movingStrike = false;
        _strikeEnabled = strike != null;
        _strikeBand = strike?.Band ?? AttackHeight.Mid;
        _strikeCenter = strike is { Radius: > 0f } ? strike.Center : StrikeZones.Point(_strikeBand, strike?.Distance ?? 0f);
        _strikeRadius = strike is { Radius: > 0f } ? strike.Radius : StrikeZones.Radius;
        _radiusShown = -1f;
    }

    private void UpdateStrikeGizmo()
    {
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var position = frame.ToWorld(_strikeCenter);
        var rotation = frame.Rotation;
        if (_strikeGizmo.Update(ref position, ref rotation, CameraPosition, !Input.IsMouseCapturedByUi))
            _strikeCenter = frame.ToLocal(position);
    }

    public PoseStrike? CaptureStrike()
    {
        if (!_strikeEnabled || !_rigReady || !SkeletonHierarchy.IsAlive(_preview)) return null;
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var tips = WeaponTips(frame);
        var strike = new PoseStrike
        {
            Center = _strikeCenter, Radius = _strikeRadius, Band = _strikeBand,
            Distance = MathF.Max(0f, _strikeCenter.Z)
        };
        // Include contact bones (knees, elbows, head) and the actual IK endpoints of this rig.
        foreach (var bone in StrikeZones.StrikingBones.Union(_effectors.Where(e => e.Enabled).Select(e => e.Bone)))
        {
            if (!_boneLookup.TryGetValue(bone, out var entity) || !SkeletonHierarchy.IsAlive(entity)) continue;
            Vector3 local = frame.ToLocal(BoneWorldPosition(bone));
            Vector3 point = tips != null && tips.TryGetValue(bone, out var tip) ? tip : local;
            Vector3 offset = point - _strikeCenter;
            if (!float.IsFinite(offset.LengthSquared()) || offset.LengthSquared() > _strikeRadius * _strikeRadius) continue;
            strike.Effectors.Add(new PoseStrikeEffector { Bone = bone, Offset = offset, Tip = point - local });
        }
        return strike;
    }

    /// <summary>The tip of the melee weapon in the preview's hand, by the hand bone holding it, in the body's frame: the
    /// tip is what the strike targeting aims, not the hand.</summary>
    private Dictionary<string, Vector3>? WeaponTips(PoseAuthoring.RigFrame frame)
    {
        if (_weaponId.Length == 0) return null;
        var def = Proto.TryIndex<WeaponDefinitionPrototype>(_weaponId);
        if (def?.MeleeTip() is not { } tipLocal) return null;
        foreach (var p in _heldView.Placed(_preview))
        {
            if (p.Where != HeldWeaponViewSystem.Where.InHand || p.Weapon != def.ID) continue;
            return new Dictionary<string, Vector3> { [def.HandBone] = frame.ToLocal(p.ToWorld(tipLocal)) };
        }
        return null;
    }

    private bool HandleStrike(string action, string text)
    {
        switch (action)
        {
            case "anim:strike-toggle":
                _strikeEnabled = !_strikeEnabled;
                _movingStrike = _strikeEnabled;
                break;
            case "anim:strike-move":
                _strikeEnabled = true;
                _movingStrike = !_movingStrike;
                break;
            case "anim:strike-high": _strikeBand = AttackHeight.High; _strikeEnabled = true; break;
            case "anim:strike-mid": _strikeBand = AttackHeight.Mid; _strikeEnabled = true; break;
            case "anim:strike-low": _strikeBand = AttackHeight.Low; _strikeEnabled = true; break;
            case "anim:strike-radius-dec": _strikeRadius = MathF.Max(0.001f, _strikeRadius - 0.05f); break;
            case "anim:strike-radius-inc": _strikeRadius += 0.05f; break;
            case "anim:strike-radius":
                _radiusShown = -1f;
                if (!float.TryParse(text.Trim().TrimEnd('m', 'M'), NumberStyles.Float, CultureInfo.InvariantCulture, out float radius)
                    || !float.IsFinite(radius) || radius < 0.001f)
                {
                    SetStatus("Enter a radius of at least 0.001 m.");
                    return true;
                }
                _strikeRadius = radius;
                break;
            default: return false;
        }
        if (_movingStrike) _dragEffector = -1;
        SetStatus(_movingStrike ? "Drag the strike point using the arrows. Done returns to posing." :
            _strikeEnabled ? $"Target height {_strikeBand}. Save the pose to keep the sphere." : "Strike disabled for this pose.");
        return true;
    }

    private void DrawStrikeZones(PoseAuthoring.RigFrame frame)
    {
        SetText(_strikeToggle, _strikeEnabled ? "Strike: on" : "Strike: off");
        SetText(_strikeMove, _movingStrike ? "Done" : "Move point");
        SetText(_highButton, _strikeBand == AttackHeight.High ? "[High]" : "High");
        SetText(_midButton, _strikeBand == AttackHeight.Mid ? "[Mid]" : "Mid");
        SetText(_lowButton, _strikeBand == AttackHeight.Low ? "[Low]" : "Low");
        if (_radiusShown != _strikeRadius)
        {
            _radiusShown = _strikeRadius;
            SetText(_radiusInput, _strikeRadius.ToString("0.###", CultureInfo.InvariantCulture));
        }
        var strike = CaptureStrike();
        string text = "Strike off";
        if (strike != null)
        {
            var center = frame.ToWorld(_strikeCenter);
            var x = Vector3.Transform(Vector3.UnitX, frame.Rotation);
            var y = Vector3.Transform(Vector3.UnitY, frame.Rotation);
            var z = Vector3.Transform(Vector3.UnitZ, frame.Rotation);
            var color = strike.Effectors.Count > 0 ? new Vector4(1f, 0.7f, 0.2f, 1f) : new Vector4(0.4f, 0.8f, 1f, 0.75f);
            Pen.Point(center, color, 8f);
            Pen.Circle(center, x, y, _strikeRadius, color, 40, 1.5f);
            Pen.Circle(center, y, z, _strikeRadius, color, 40, 1.5f);
            Pen.Circle(center, z, x, _strikeRadius, color, 40, 1.5f);
            foreach (var e in strike.Effectors)
            {
                var point = frame.ToWorld(_strikeCenter + e.Offset);
                if (e.Tip != Vector3.Zero) Pen.Line(BoneWorldPosition(e.Bone), point, color, 2f);
                Pen.Point(point, color, 6f);
                Pen.Line(point, center, color, 2f);
            }
            if (_movingStrike) _strikeGizmo.Draw(Pen, center, frame.Rotation, CameraPosition);
            text = strike.Effectors.Count == 0 ? "No contacts in sphere" : string.Join(" + ", strike.Effectors.Select(e => e.Bone));
        }
        if (text != _strikeText) { _strikeText = text; SetText(_strikeLabel, text); }
    }
}
