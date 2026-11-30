using System.Reflection;
using Arch.Core;

namespace Asswipe.Shared.Engine;

public enum ExecutionPhase
{
    PrePhysics,
    Main,
    Physics,
    PostPhysics,
    Render,
    Shadow
}

