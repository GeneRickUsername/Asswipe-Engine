using System.Numerics;
using Asswipe.Shared.Components.Animation;

namespace Asswipe.Shared.Animation;

[Flags]
public enum PoseChannels : byte
{
    None = 0,
    Rotation = 1,
    Position = 2,
    Scale = 4,
    All = Rotation | Position | Scale
}

