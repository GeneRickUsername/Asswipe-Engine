using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Runs the console's history/completion keys after text input (see <see cref="DevConsoleSystem.UpdateEditing"/>).</summary>
public sealed class DevConsoleEditingSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -84; // right after WidgetTextInputSystem (-85)

    public override void Update(float deltaTime) => _console.UpdateEditing();
}

