using System.Globalization;
using System.Numerics;
using System.Text;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Hands;

public enum HandPositionMode : byte
{
    /// <summary>Explicitly authored rig/anchor-relative FABRIK effector target (position, rotation, optional pole).</summary>
    Definite = 0,
    /// <summary>Dynamically computed FABRIK effector target driven by a procedural rule at runtime.</summary>
    Procedural = 1
}

public enum HandProceduralRule : byte
{
    /// <summary>Tracks the mouse cursor ray on a plane in front of the active hand/focus with damped spring lag.</summary>
    CursorPlane = 0,
    /// <summary>Holds the hand at a camera/eye-relative offset (e.g. inspecting in front of eyes while walking).</summary>
    CameraOffset = 1,
    /// <summary>Tracks an anchor bone with local offset + optional organic breathing/idle sway.</summary>
    AnchorRelative = 2,
    /// <summary>Mirrors or tracks relative to the opposite hand's live world position (support/ready stance).</summary>
    OppositeHand = 3,
    /// <summary>Reaches along the character's aim/look direction at AimDistance + local offset.</summary>
    TargetAim = 4
}

/// <summary>
/// Authored FABRIK hand position (<c>- type: handPosition</c> in YAML), supporting both definite fixed effector
/// targets and procedural rule-driven hand positioning. Authored via HandPoseEditor or YAML.
/// </summary>
public sealed class HandPositionPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string HandBone = "hand.R";
    public string Socket = "Palm";
    public HandPositionMode Mode = HandPositionMode.Definite;
    public HandProceduralRule Rule = HandProceduralRule.AnchorRelative;

    /// <summary>Reference bone for Definite or AnchorRelative mode (empty = rig root frame, e.g. "chest", "head", "hips").</summary>
    public string AnchorBone = "chest";

    /// <summary>Target offset in metres (rig/anchor frame for Definite/AnchorRelative, camera frame for CameraOffset, etc.).</summary>
    public Vector3 Position = new(0.18f, 0.05f, 0.32f);

    /// <summary>Target rotation in Euler degrees (X pitch, Y yaw, Z roll) in the reference frame.</summary>
    public Vector3 RotationDegrees = Vector3.Zero;

    public bool UseRotation = true;
    public bool RigidGrip;
    public bool MirrorForLeftHand = true;

    /// <summary>Optional elbow pole target in rig frame (metres).</summary>
    public Vector3? Pole;

    /// <summary>Optional finger pose ID (e.g. Hand_Open, Hand_Fist).</summary>
    public string FingerPose = string.Empty;

    // --- Procedural rule parameters ---
    public float ReachRadius = 0.30f;
    public float CursorPlaneOffset = 0.045f;
    public float SpringStiffness = 190f;
    public float SpringDamping = 22f;
    public float AimDistance = 0.42f;
    public float SwayAmplitude;
    public float SwayFrequency = 1.2f;
    public float BlendSpeed = 12f;

    public HandPositionPrototype Clone() => new()
    {
        ID = ID,
        HandBone = HandBone,
        Socket = Socket,
        Mode = Mode,
        Rule = Rule,
        AnchorBone = AnchorBone,
        Position = Position,
        RotationDegrees = RotationDegrees,
        UseRotation = UseRotation,
        RigidGrip = RigidGrip,
        MirrorForLeftHand = MirrorForLeftHand,
        Pole = Pole,
        FingerPose = FingerPose,
        ReachRadius = ReachRadius,
        CursorPlaneOffset = CursorPlaneOffset,
        SpringStiffness = SpringStiffness,
        SpringDamping = SpringDamping,
        AimDistance = AimDistance,
        SwayAmplitude = SwayAmplitude,
        SwayFrequency = SwayFrequency,
        BlendSpeed = BlendSpeed
    };

    public static string SerializeList(IEnumerable<HandPositionPrototype> list)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Authored FABRIK hand positions (Definite & Procedural). Editable in Studio > Hand Pose Editor.");
        foreach (var p in list.OrderBy(x => x.ID, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine("- type: handPosition");
            sb.AppendLine($"  id: {p.ID}");
            sb.AppendLine($"  handBone: {p.HandBone}");
            if (!string.IsNullOrEmpty(p.Socket)) sb.AppendLine($"  socket: {p.Socket}");
            sb.AppendLine($"  mode: {p.Mode}");
            if (p.Mode == HandPositionMode.Procedural) sb.AppendLine($"  rule: {p.Rule}");
            if (!string.IsNullOrEmpty(p.AnchorBone)) sb.AppendLine($"  anchorBone: {p.AnchorBone}");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  position: [{0:0.####}, {1:0.####}, {2:0.####}]", p.Position.X, p.Position.Y, p.Position.Z));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  rotationDegrees: [{0:0.##}, {1:0.##}, {2:0.##}]", p.RotationDegrees.X, p.RotationDegrees.Y, p.RotationDegrees.Z));
            sb.AppendLine($"  useRotation: {(p.UseRotation ? "true" : "false")}");
            sb.AppendLine($"  rigidGrip: {(p.RigidGrip ? "true" : "false")}");
            sb.AppendLine($"  mirrorForLeftHand: {(p.MirrorForLeftHand ? "true" : "false")}");
            if (p.Pole is { } pole)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  pole: [{0:0.####}, {1:0.####}, {2:0.####}]", pole.X, pole.Y, pole.Z));
            if (!string.IsNullOrEmpty(p.FingerPose)) sb.AppendLine($"  fingerPose: {p.FingerPose}");
            if (p.Mode == HandPositionMode.Procedural)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  reachRadius: {0:0.###}", p.ReachRadius));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  cursorPlaneOffset: {0:0.####}", p.CursorPlaneOffset));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  springStiffness: {0:0.##}", p.SpringStiffness));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  springDamping: {0:0.##}", p.SpringDamping));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  aimDistance: {0:0.###}", p.AimDistance));
                if (p.SwayAmplitude > 1e-5f)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  swayAmplitude: {0:0.####}", p.SwayAmplitude));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  swayFrequency: {0:0.###}", p.SwayFrequency));
                }
            }
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  blendSpeed: {0:0.##}", p.BlendSpeed));
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
