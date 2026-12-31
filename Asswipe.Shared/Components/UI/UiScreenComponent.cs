namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Marks the root widget of the active full-screen menu (main menu, server browser, ...).
/// UiScreenSystem keeps at most one alive and despawns the whole tree on navigation.
/// </summary>
public struct UiScreenComponent : IComponent
{
    public string ScreenId;

    /// <summary>Screen shown when Escape is pressed on this one (empty = Escape does nothing).</summary>
    public string Back;

    /// <summary>The game gets no keys or clicks while it is open. An editor whose ghost has hands lets them through.</summary>
    public bool Modal;

    public UiScreenComponent()
    {
        ScreenId = string.Empty;
        Back = string.Empty;
        Modal = true;
    }
}


