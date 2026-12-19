using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Where a knockout is (see <see cref="KnockoutComponent"/>).</summary>
public enum KnockoutState : byte
{
    None = 0,
    /// <summary>Rocked: swaying and stumbling, trying to stay on its feet.</summary>
    Woozy = 1,
    /// <summary>The legs give way: the active ragdoll's hold on the pose fades and it goes down.</summary>
    Falling = 2,
    /// <summary>Out cold on the floor; it gets up once this ends.</summary>
    Out = 3
}

