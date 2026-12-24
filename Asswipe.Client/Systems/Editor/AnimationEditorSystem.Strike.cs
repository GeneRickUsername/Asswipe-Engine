using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Strike points. Three points stand in front of the preview, high, middle and low, as far out as the strike distance
/// (about arm's reach when it is 0)
/// (<see cref="StrikeZones"/>), each inside a sphere. They stand for the opponent's vital spots: pose the limbs that
/// should land the blow inside a sphere (a fist for a jab, both hands for a clap, the head for a headbutt). Every striking
/// limb inside a sphere is highlighted and joined to its point; on Save the pose stores that band, those limbs and each
/// one's offset from the point (<see cref="PosePrototype.Strike"/>), plus the strike distance set here (the distance to
/// the opponent the blow is made for; 0 = any). A pose with no limb in a sphere is not a strike pose and stores nothing.
/// </summary>
public sealed partial class AnimationEditorSystem
{
    public const float StrikeDistanceStep = 0.05f;

    private static readonly Vector4 StrikeZoneColor = new(0.85f, 0.35f, 0.3f, 0.45f);
    private static readonly Vector4 StrikeZoneHotColor = new(1f, 0.45f, 0.3f, 0.95f);
    private static readonly Vector4 StrikeLimbColor = new(1f, 0.85f, 0.3f, 1f);

    private readonly List<string> _targetOptions = new() { "Auto" };
    private string _strikeTarget = string.Empty;
    private Entity _targetButton;
    private float _strikeDistance;
    private Entity _strikeLabel, _strikeDistanceInput;
    private string _strikeText = string.Empty;
    private float _strikeDistanceShown = -1f;

    /// <summary>The strike distance written with the pose (m; 0 = any).</summary>
    public float StrikeDistance
    {
        get => _strikeDistance;
        set { _strikeDistance = MathF.Round(Math.Clamp(value, 0f, 5f), 3); _uiDirty = true; }
    }

    private void AttachStrike(Entity root)
    {
        _targetButton = Proto.FindWidget(root, "StrikeTargetButton");
        _strikeLabel = Proto.FindWidget(root, "StrikeLabel");
        _strikeDistanceInput = Proto.FindWidget(root, "StrikeDistanceInput");
        _strikeText = string.Empty;
        _strikeDistanceShown = -1f;
    }

    /// <summary>The strike the preview's current pose makes (null: no striking limb inside a sphere).</summary>
    public PoseStrike? CaptureStrike()
    {
        if (!_rigReady || !SkeletonHierarchy.IsAlive(_preview)) return null;
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var bones = new List<(string, Vector3)>();
        foreach (var bone in StrikeZones.StrikingBones)
        {
            var at = BoneWorldPosition(bone);
            if (!double.IsFinite(at.X + at.Y + at.Z) || (at.X == 0 && at.Y == 0 && at.Z == 0)) continue;
            bones.Add((bone, frame.ToLocal(at)));
        }
        var strike = StrikeZones.Capture(bones, _strikeDistance, WeaponTips(frame));
        if (strike != null) strike.TargetBone = _strikeTarget;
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
            case "anim:strike-target": ToggleDropdown(_targetDrop); return true;
            case "anim:strike-distance-dec": StrikeDistance -= StrikeDistanceStep; break;
            case "anim:strike-distance-inc": StrikeDistance += StrikeDistanceStep; break;
            case "anim:strike-distance-clear": StrikeDistance = 0f; break;
            case "anim:strike-distance":
            {
                string s = text.Trim().TrimEnd('m', 'M').Trim();
                if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d >= 0f) StrikeDistance = d;
                else SetStatus($"'{s}' isn't a distance in metres.");
                break;
            }
            default: return false;
        }
        SetStatus($"Strike distance {(_strikeDistance > 0f ? $"{_strikeDistance:0.00} m" : "any")}. Save the pose to keep it.");
        return true;
    }

    /// <summary>Draws the three points and their spheres, and joins each striking limb inside one to its point.</summary>
    private void DrawStrikeZones(PoseAuthoring.RigFrame frame)
    {
        var strike = CaptureStrike();
        _targetOptions.Clear();
        _targetOptions.Add("Auto");
        if (strike != null)
            foreach (var contact in strike.Effectors)
                if (StrikePoseSystem.Steerable(_preview, contact.Bone)) _targetOptions.Add(contact.Bone);
        if (_targetButton.IsAlive())
        {
            string selected = _strikeTarget.Length == 0 ? "Auto" :
                _targetOptions.Contains(_strikeTarget) ? _strikeTarget : $"{_strikeTarget} (outside)";
            SetText(_targetButton, $"Aim: {selected} {DropdownArrow(_targetDrop)}");
        }
        Vector3 right = Vector3.Transform(Vector3.UnitX, frame.Rotation), up = Vector3.Transform(Vector3.UnitY, frame.Rotation), fwd = Vector3.Transform(Vector3.UnitZ, frame.Rotation);
        foreach (var band in StrikeZones.Bands)
        {
            var at = frame.ToWorld(StrikeZones.Point(band, _strikeDistance));
            bool hot = strike != null && strike.Band == band;
            var color = hot ? StrikeZoneHotColor : StrikeZoneColor;
            Pen.Point(at, color, hot ? 9f : 6f);
            Pen.Circle(at, right, up, StrikeZones.Radius, color, 24, hot ? 2f : 1.2f);
            Pen.Circle(at, fwd, up, StrikeZones.Radius, color, 24, hot ? 2f : 1.2f);
            Pen.Circle(at, right, fwd, StrikeZones.Radius, color, 24, hot ? 2f : 1.2f);
            if (!hot) continue;
            foreach (var e in strike!.Effectors)
            {
                var hand = BoneWorldPosition(e.Bone);
                var tipAt = e.Tip == Vector3.Zero ? hand : frame.ToWorld(frame.ToLocal(hand) + e.Tip);
                if (e.Tip != Vector3.Zero) Pen.Line(hand, tipAt, StrikeLimbColor, 2f);
                bool primary = e.Bone == _strikeTarget;
                Pen.Line(tipAt, at, primary ? new Vector4(0.2f, 1f, 0.9f, 1f) : StrikeLimbColor, primary ? 4f : 2f);
            }
        }

        string text = strike == null
            ? $"Strike: no limb in a strike sphere (not a strike pose)\ndistance {(_strikeDistance > 0f ? $"{_strikeDistance:0.00} m" : "any")}"
            : $"Strike: {strike.Band}, {string.Join(" + ", strike.Effectors.Select(e => e.Bone))}\ndistance {(_strikeDistance > 0f ? $"{_strikeDistance:0.00} m" : "any")}";
        if (text != _strikeText)
        {
            _strikeText = text;
            if (_strikeLabel.IsAlive()) SetText(_strikeLabel, text);
        }
        // The field follows the value when it changes (buttons, a loaded pose), not while it is typed in.
        if (_strikeDistanceInput.IsAlive() && _strikeDistanceShown != _strikeDistance)
        {
            _strikeDistanceShown = _strikeDistance;
            SetText(_strikeDistanceInput, _strikeDistance.ToString("0.00", CultureInfo.InvariantCulture));
        }
    }
}
