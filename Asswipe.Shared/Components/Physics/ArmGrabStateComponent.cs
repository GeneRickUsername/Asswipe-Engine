using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>Both arms' self-preservation state (ArmSelfPreservationSystem). Added at runtime.</summary>
public struct ArmGrabStateComponent : IComponent
{
    [YamlIgnore] public ArmGrab Left;
    [YamlIgnore] public ArmGrab Right;
    /// <summary>Torso lunge applied this step (radians about <see cref="LungeAxis"/>, world).</summary>
    [YamlIgnore] public float Lunge;
    [YamlIgnore] public Vector3 LungeAxis;
    /// <summary>Spine curl toward the wound this step (radians).</summary>
    [YamlIgnore] public float Curl;
    /// <summary>Grabs taken (tests, debug).</summary>
    [YamlIgnore] public int Grabs;
}

