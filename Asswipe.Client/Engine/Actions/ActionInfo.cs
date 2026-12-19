namespace Asswipe.Client.Engine.Actions;

/// <summary>Display and default data for one <see cref="GameAction"/>.</summary>
public sealed record ActionInfo(GameAction Action, string Label, string Category, ActionContext Context, InputBinding[] Defaults);

