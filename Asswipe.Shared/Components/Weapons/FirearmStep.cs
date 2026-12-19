using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>
/// One deliberate handling action. Each takes <see cref="FirearmComponent"/>'s time for it, during which the trigger and
/// other steps are blocked; its effect lands when it completes (see FirearmMechanics).
/// </summary>
public enum FirearmStep : byte
{
    None = 0,
    /// <summary>Drop the magazine out of the well into the pouch (it keeps its rounds).</summary>
    EjectMagazine,
    /// <summary>Seat the fullest magazine from the pouch (the well must be empty).</summary>
    InsertMagazine,
    /// <summary>Pull the slide fully back and let it go: extracts whatever is chambered, cocks the hammer, feeds the next round.</summary>
    RackSlide,
    /// <summary>Slide stop: releases a locked-back slide (feeding a round), or pulls the slide back and locks it open.</summary>
    SlideStop,
    /// <summary>Thumb safety on/off. On, it blocks the trigger and the slide.</summary>
    ToggleSafety,
    /// <summary>Ease the slide back a little to look into the chamber (changes nothing).</summary>
    PressCheck,
    /// <summary>Thumb the hammer back (the slide must be closed).</summary>
    CockHammer,
}

