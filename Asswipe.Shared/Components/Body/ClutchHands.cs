namespace Asswipe.Shared.Components.Body;

/// <summary>Which hands hold a wound.</summary>
[Flags]
public enum ClutchHands : byte { None = 0, Left = 1, Right = 2, Both = Left | Right }

