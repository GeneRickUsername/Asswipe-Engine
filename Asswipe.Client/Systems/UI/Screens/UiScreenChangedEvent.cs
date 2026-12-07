using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>Raised after a screen was spawned (or with an empty id when all screens closed).</summary>
public readonly record struct UiScreenChangedEvent(string ScreenId, Entity Root);

