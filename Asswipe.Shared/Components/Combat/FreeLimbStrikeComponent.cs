using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>While active, a fighter whose weapon hand is bound or held strikes with its body's natural weapon instead.</summary>
[NotReplicated]
public struct FreeLimbStrikeComponent : IComponent
{
    [YamlIgnore] public bool Active;
}
