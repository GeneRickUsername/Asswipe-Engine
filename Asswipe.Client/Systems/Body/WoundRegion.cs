using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>Where on the body a wound is, for how it is held.</summary>
public enum WoundRegion : byte
{
    /// <summary>Head, neck and trunk: held with both hands.</summary>
    Trunk,
    /// <summary>An arm: held by the other hand, the hurt arm tucked in to the body.</summary>
    Arm,
    /// <summary>A leg: the character bends over to hold it with both hands.</summary>
    Leg,
}

