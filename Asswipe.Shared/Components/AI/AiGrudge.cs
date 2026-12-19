using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

/// <summary>A character that struck this one (hit or blocked): fair game whatever its team, for <see cref="Left"/> seconds.</summary>
public struct AiGrudge
{
    public Entity Entity;
    public float Left;
}

