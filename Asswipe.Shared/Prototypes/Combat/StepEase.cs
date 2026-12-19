using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How a pose step's blend accelerates.</summary>
public enum StepEase : byte
{
    Smooth = 0,
    Linear,
    /// <summary>Starts slow, ends fast (a strike that whips through).</summary>
    In,
    /// <summary>Starts fast, ends slow (settling into a guard).</summary>
    Out,
    /// <summary>Snaps to the pose at the step's start.</summary>
    Step,
}

