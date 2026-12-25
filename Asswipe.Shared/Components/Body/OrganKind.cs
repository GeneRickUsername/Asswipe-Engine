namespace Asswipe.Shared.Components.Body;

/// <summary>What an organ does for the body (BodySystem, NerveSystem and CirculationSystem read it).</summary>
public enum OrganKind : byte
{
    Other = 0,
    /// <summary>Destroyed: instant death. Damaged: concussion (consciousness drops).</summary>
    Brain,
    /// <summary>Pumps blood (CirculationSystem). Stopped: oxygen runs out, then unconsciousness and death.</summary>
    Heart,
    /// <summary>Oxygenates the blood; each lung carries half.</summary>
    Lung,
    Liver,
    Stomach,
    /// <summary>Sees, for the side it is on (<see cref="Systems.Body.BodySenses"/>).</summary>
    Eye,
    /// <summary>Hears, for the side it is on.</summary>
    Ear
}

