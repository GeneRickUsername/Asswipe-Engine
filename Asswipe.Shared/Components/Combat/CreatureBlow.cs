using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Components.Combat;

/// <summary>A blow of one bone of a creature.</summary>
/// <param name="From">The bone that the reach is measured from.</param>
/// <param name="Reach">How far (m) the bone gets from there.</param>
public sealed record CreatureBlow(string Bone, string From, float Reach, PartBlow Blow);
