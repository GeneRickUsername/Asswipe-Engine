using Asswipe.Shared.Engine;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Hit points (<c>- type: Health</c>). DamageSystem lowers it; reaching 0 makes the hit lethal (limp ragdoll).</summary>
public struct HealthComponent : IComponent
{
    public float Max;

    [YamlIgnore] public float Current;
    [YamlIgnore] public bool Initialized;

    public HealthComponent() { Max = 100f; Current = 100f; Initialized = false; }

    public readonly bool Dead => Initialized && Current <= 0f;
}
