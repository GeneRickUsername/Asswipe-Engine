namespace Asswipe.Client.Engine;

/// <summary>
/// Engine-level cursor modes, mapped onto GLFW cursor input modes by <see cref="Input.SetCursorMode"/>.
/// </summary>
public enum EngineCursorMode
{
    /// <summary>GLFW_CURSOR_NORMAL: visible, free-moving cursor.</summary>
    Normal,

    /// <summary>GLFW_CURSOR_DISABLED with raw mouse motion: hidden, locked, unbounded deltas (mouse look).</summary>
    Raw,

    /// <summary>GLFW_CURSOR_HIDDEN: invisible while over the window, but not locked.</summary>
    Hidden
}
