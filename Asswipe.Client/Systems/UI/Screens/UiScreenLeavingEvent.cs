namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>The user goes from one screen to another (Escape, or a button that leads there). An editor with unsaved work cancels it.</summary>
public record struct UiScreenLeavingEvent(string From, string To, bool Cancelled = false);
