using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>Which foot is in the air on a catch step.</summary>
public enum SwingFoot : byte
{
    None,
    Left,
    Right
}

