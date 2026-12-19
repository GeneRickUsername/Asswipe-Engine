using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>The direction held when a move is picked (relative to the character: forward is the way it faces).</summary>
public enum MoveDirection : byte
{
    Any = 0,
    Neutral,
    Forward,
    Back,
    Left,
    Right,
    /// <summary>Left or right.</summary>
    Side,
}

