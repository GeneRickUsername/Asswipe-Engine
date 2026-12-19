using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>The rig's camera entity, at the pole end. Only the local player's is ever the active camera.</summary>
public struct RigCameraComponent : IComponent
{
    public Entity Owner;
}

