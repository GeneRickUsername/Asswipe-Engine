using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What a weapon's zone does on contact.</summary>
public enum ZoneKind : byte
{
    /// <summary>A sharp edge: it cuts.</summary>
    Edge = 0,
    /// <summary>A point: it pierces.</summary>
    Point,
    /// <summary>The flat, the haft or the guard: it bludgeons.</summary>
    Flat,
    /// <summary>A fist, elbow, knee, foot or a hammer's head: it bludgeons.</summary>
    Bludgeon,
}

