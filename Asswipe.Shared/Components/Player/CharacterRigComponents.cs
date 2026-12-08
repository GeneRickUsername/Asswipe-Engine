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

    /// <summary>
    /// Arena framing (free movement off the lanes): the camera sits centred above and behind the head instead of over the
    /// shoulder. Shoulder offset, lift above the pivot and boom length there (aiming still goes over the shoulder).
    /// </summary>
    public float ArenaShoulderOffset;
    public float ArenaCameraLift;
    public float ArenaPoleLength;
    /// <summary>0 = shoulder framing .. 1 = arena framing (eases while moving between lanes and the arena).</summary>
    [YamlIgnore] public float ArenaBlend;

    [YamlIgnore] public Entity Pole;
    [YamlIgnore] public Entity Camera;

    public CharacterRigComponent()
    {
        PoleHeight = 1.55f; PoleLength = 2.6f; AdsPoleLength = 1.0f; ShoulderOffset = 0.5f; CameraLift = 0.15f;
        FieldOfView = 70f; AdsFieldOfView = 48f; MinPitch = -70f; MaxPitch = 75f; AimRange = 300f; LookSensitivity = 0.0025f;
        ShoulderHeight = 1.42f;
        ArenaShoulderOffset = 0f; ArenaCameraLift = 0.6f; ArenaPoleLength = 3.1f; ArenaBlend = 0f;
        Pole = Entity.Null; Camera = Entity.Null;
    }
}

/// <summary>
/// Where a character looks and aims (<c>- type: Aim</c>), independent of where its body faces. <see cref="Yaw"/>/<see cref="Pitch"/>
/// come from the owner's mouse (sent to the server in PlayerInputMessage) or from AI; CharacterRigSystem traces the aim
/// each tick and fills the world-space results that weapons use.
/// </summary>
public struct AimComponent : IComponent
{
    /// <summary>World yaw about up (radians; 0 = +Z, + turns toward +X).</summary>
    public float Yaw;
    /// <summary>Pitch (radians, + = up).</summary>
    public float Pitch;
    /// <summary>Aiming down sights (tighter camera, slower look, steadier weapon).</summary>
    public bool Aiming;

    [YamlIgnore] public bool Initialized;
    /// <summary>0..1 hip-to-ADS blend.</summary>
    [YamlIgnore] public float Zoom;
    /// <summary>Camera-forward direction (world).</summary>
    [YamlIgnore] public Vector3 LookDirection;
    /// <summary>Weapon shoulder (world, float): shots start here.</summary>
    [YamlIgnore] public Vector3 Origin;
    /// <summary>Unit direction from <see cref="Origin"/> to <see cref="Target"/>.</summary>
    [YamlIgnore] public Vector3 Direction;
    /// <summary>What the crosshair is on (world), or the end of the aim range.</summary>
    [YamlIgnore] public Vector3 Target;
    [YamlIgnore] public bool HasTarget;
    [YamlIgnore] public float TargetDistance;

    public AimComponent()
    {
        Yaw = 0f; Pitch = 0f; Aiming = false; Initialized = false; Zoom = 0f;
        LookDirection = Vector3.UnitZ; Origin = Vector3.Zero; Direction = Vector3.UnitZ; Target = Vector3.Zero; HasTarget = false; TargetDistance = 0f;
    }
}

/// <summary>The rig's pole entity (pivot at the character's neck, rotated to the aim, scaled along +Z to its length).</summary>
public struct RigPoleComponent : IComponent
{
    public Entity Owner;
    public float Length;
}

/// <summary>The rig's camera entity, at the pole end. Only the local player's is ever the active camera.</summary>
public struct RigCameraComponent : IComponent
{
    public Entity Owner;
}

/// <summary>
/// Client-only marker: this replicated character is the one this client controls, so it is predicted locally (movement,
/// rig, aim) instead of being driven purely by server snapshots. Never set on the server.
/// </summary>
public struct PredictedLocallyComponent : IComponent { }

/// <summary>
/// Server-written: the last <see cref="Asswipe.Shared.Network.Messages.PlayerInputMessage.Sequence"/> applied to this
/// character. Replicated with its transform so the owning client can compare the server position with what it predicted
/// for that same input instead of with where it is now.
/// </summary>
public struct InputAckComponent : IComponent
{
    /// <summary>Last input whose effects are in this tick's simulated state (set after the simulation ran).</summary>
    public uint Sequence;
    /// <summary>Last input received (applied to the intents, not yet simulated).</summary>
    public uint Received;
}
