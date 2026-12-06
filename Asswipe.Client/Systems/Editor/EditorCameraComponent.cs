using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Editor;

public struct EditorCameraComponent : IComponent
{
    public float Yaw;       // Radians around Y/up
    public float Pitch;     // Radians vertical angle
    public float Distance;  // Distance from (0, 0, 0)
    public float MinDistance;
    public float MaxDistance;
}

