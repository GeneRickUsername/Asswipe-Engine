namespace Asswipe.Shared.Components.UI;

/// <summary>
/// One-shot UI command stored as its own entity. Click handlers and console commands create these instead of
/// spawning/despawning widgets directly (which could happen mid-iteration); the UI systems consume and destroy them.
/// </summary>
public struct UiRequestComponent : IComponent
{
    public UiRequestKind Kind;
    public string Target;
    public string Argument;

    public UiRequestComponent()
    {
        Kind = UiRequestKind.ShowScreen;
        Target = string.Empty;
        Argument = string.Empty;
    }
}

