using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// A bind rail (<c>{ bone, offset, vector, slide }</c>): a segment from the socket (bone + offset, in the bone's frame)
/// along <see cref="Vector"/>. A blow that binds is held against it: at the point it met (no slide), or sliding along it to
/// the end over the bind (slide).
/// </summary>
/// <summary>Which button picks a move.</summary>
public enum MoveInput : byte
{
    Light = 0,
    Heavy,
}

