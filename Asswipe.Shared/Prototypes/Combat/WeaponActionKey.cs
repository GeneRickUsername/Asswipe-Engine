using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class WeaponActionKey
{
    /// <summary>Seconds from the start of the action.</summary>
    public float Time;
    /// <summary>How far the slide / bolt is back (m).</summary>
    public float Slide;
    /// <summary>Hammer back (0 down .. 1 cocked).</summary>
    public float Hammer;
    /// <summary>Roll of the weapon about its barrel (degrees, + = top to the left).</summary>
    public float Cant;
    /// <summary>How far the magazine has dropped out of the well (m).</summary>
    public float Magazine;
    /// <summary>Bow draw (0 rest .. 1 full).</summary>
    public float Draw;
    /// <summary>Where the off hand is: a socket name, "Pouch" (the belt), or empty for the SupportHand socket.</summary>
    public string Support = string.Empty;
    /// <summary>Fired when playback passes this key: a FirearmStep name, TriggerPull, Nock, Loose, Release, Strike, or any custom tag.</summary>
    public string Event = string.Empty;
}

