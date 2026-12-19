using Asswipe.Shared.Components.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A thrown weapon in flight.</summary>
public sealed class ThrownProjectile
{
    public Entity Thrower;
    public string Weapon = string.Empty;
    public Vector3D<double> Position;
    public Vector3 Velocity;
    public DamageInput Input;
    public float Age;
    public AppliedHit? Hit;
}

