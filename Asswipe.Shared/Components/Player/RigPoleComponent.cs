using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>The rig's pole entity (pivot at the character's neck, rotated to the aim, scaled along +Z to its length).</summary>
public struct RigPoleComponent : IComponent
{
    public Entity Owner;
    public float Length;
}

