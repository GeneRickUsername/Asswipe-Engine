using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Physics;

/// <summary>Closest static-geometry hit of a world ray.</summary>
public struct WorldHit
{
    public float Distance;
    public Vector3 Normal;
}

