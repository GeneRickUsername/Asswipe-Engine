namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>Raised after a screen was spawned (or with an empty id when all screens closed).</summary>
public readonly record struct UiScreenChangedEvent(string ScreenId, Entity Root);

