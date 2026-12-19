using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public enum BrushTag : byte
{
    Floor = 0,
    Wall,
    Platform,
    Ramp,
    Cover,
    Trim
}

