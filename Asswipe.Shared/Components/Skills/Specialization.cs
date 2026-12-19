using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Skills;

/// <summary>Attack and defense are additive bonuses; speed shaves 0.10 s off a timer per point.</summary>
public struct Specialization
{
    public int Attack { get; set; }
    public int Defense { get; set; }
    public int Speed { get; set; }
}

