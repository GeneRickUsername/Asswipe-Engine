using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>
/// A player character's camera rig (<c>- type: CharacterRig</c>): a pole (boom) anchored <see cref="PoleHeight"/> above the
/// feet that swings with the aim, and a camera at its end, over the shoulder. CharacterRigSystem spawns both as entities
/// owned by the character (<see cref="RigPoleComponent"/>, <see cref="RigCameraComponent"/>) on whichever side runs it:
/// the dedicated server (pivot, aim ray) and every client (the local player's camera is the one that gets activated).
///
/// <para>The rig follows the body's position only. Its orientation comes from <see cref="AimComponent"/> (world yaw and
/// pitch), so turning the body with tank controls never drags the camera, and looking around never turns the body.</para>
/// </summary>
public struct CharacterRigComponent : IComponent
{
    /// <summary>Pole pivot above the feet (m), roughly the neck.</summary>
    public float PoleHeight;
    /// <summary>Boom length from the pivot to the camera (m).</summary>
    public float PoleLength;
    /// <summary>Boom length while aiming down sights (m).</summary>
    public float AdsPoleLength;
    /// <summary>Over-the-shoulder offset to the right (m).</summary>
    public float ShoulderOffset;
    /// <summary>Camera lift above the pole end (m).</summary>
    public float CameraLift;
    public float FieldOfView;
    public float AdsFieldOfView;
    /// <summary>Pitch limits (degrees, + = up).</summary>
    public float MinPitch;
    public float MaxPitch;
    /// <summary>Longest aim trace (m).</summary>
    public float AimRange;
    /// <summary>Mouse look sensitivity (radians per pixel).</summary>
    public float LookSensitivity;
    /// <summary>Height of the weapon shoulder above the feet (m): aim rays leave from there toward the crosshair target.</summary>
    public float ShoulderHeight;

    /// <summary>The bone the eyes are on, the eyes from it (m: right, up, forward, as the body faces), and how far down they look at an item held up to them (degrees).</summary>
    public string HeadBone;
    public Vector3 Eyes;
    public float CloseLookTilt;

    /// <summary>
    /// Arena framing (free movement off the lanes): the camera sits centred above and behind the head instead of over the
    /// shoulder. Shoulder offset, lift above the pivot and boom length there (aiming still goes over the shoulder).
    /// </summary>
    public float ArenaShoulderOffset;
    public float ArenaCameraLift;
    public float ArenaPoleLength;
    /// <summary>0 = shoulder framing .. 1 = arena framing (eases while moving between lanes and the arena).</summary>
    [YamlIgnore] public float ArenaBlend;
    /// <summary>The view is out of the character's eyes, how far it has got there (0..1), and where they are from the body (as it faces), steadied.</summary>
    [YamlIgnore] public bool FirstPerson;
    [YamlIgnore] public float FirstBlend;
    [YamlIgnore] public Vector3 EyesAt;
    /// <summary>In first person: how far the view is in the eye behind a gun's sights (0..1), and where that eye is from the body (world axes).</summary>
    [YamlIgnore] public float SightBlend;
    [YamlIgnore] public Vector3 SightEye;
    /// <summary>How far sitting lowers the pole and the shoulders (m), and how far down they are (0..1).</summary>
    public float SitDrop;
    [YamlIgnore] public float SitBlend;

    /// <summary>0 = normal framing .. 1 = framing the panel of the machine being operated (see <see cref="Asswipe.Shared.Machines.MachineView"/>), or the item looked at closely.</summary>
    [YamlIgnore] public float MachineBlend;
    /// <summary>The last machine framing, kept so the camera can ease back out after leaving.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> MachineCameraPosition;
    [YamlIgnore] public Quaternion MachineCameraRotation;
    [YamlIgnore] public float MachineCameraFov, MachineCameraNear;
    /// <summary>Width over height of the screen, set by the client so a panel is framed to fit it.</summary>
    [YamlIgnore] public float ViewAspect;

    [YamlIgnore] public Entity Pole;
    [YamlIgnore] public Entity Camera;

    public CharacterRigComponent()
    {
        PoleHeight = 1.55f; PoleLength = 2.6f; AdsPoleLength = 1.0f; ShoulderOffset = 0.5f; CameraLift = 0.15f;
        FieldOfView = 70f; AdsFieldOfView = 48f; MinPitch = -70f; MaxPitch = 75f; AimRange = 300f; LookSensitivity = 0.0025f;
        ShoulderHeight = 1.42f;
        HeadBone = "head"; Eyes = new Vector3(0f, 0.09f, 0.13f); CloseLookTilt = 20f;
        ArenaShoulderOffset = 0f; ArenaCameraLift = 0.6f; ArenaPoleLength = 3.1f; ArenaBlend = 0f; SightBlend = 0f; SightEye = default; FirstPerson = false; FirstBlend = 0f; EyesAt = default;
        SitDrop = 0.4f; SitBlend = 0f;
        MachineBlend = 0f; MachineCameraPosition = default; MachineCameraRotation = Quaternion.Identity; MachineCameraFov = 0f; ViewAspect = 16f / 9f;
        Pole = Entity.Null; Camera = Entity.Null;
    }
}

