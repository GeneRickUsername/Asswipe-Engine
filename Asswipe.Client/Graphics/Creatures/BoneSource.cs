namespace Asswipe.Client.Graphics.Creatures;

/// <summary>Where a bone of a joined creature came from.</summary>
/// <param name="Joint">The creature's joint it came with. -1: the body.</param>
/// <param name="Part">The part, and <paramref name="Bone"/> what it is called in there.</param>
/// <param name="Mirrored">It is on the other side of how the part was made.</param>
public readonly record struct BoneSource(int Joint, string Part, string Bone, bool Mirrored);
