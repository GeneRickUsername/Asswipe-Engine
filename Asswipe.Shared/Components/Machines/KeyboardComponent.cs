using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a control that is a button (<c>- type: Keyboard</c>): pressing it gives it the player's keyboard, and what is typed
/// goes down the wire on its pin, one character code after another. With a <see cref="NumpadComponent"/> it has a few keys of its own instead.
/// </summary>
[NotReplicated]
public struct KeyboardComponent : IComponent
{
    /// <summary>The net it types on. Empty while it isn't connected.</summary>
    public string Pin = "keys";
    /// <summary>Its size (m), for the keys drawn on it.</summary>
    public System.Numerics.Vector2 Size = new(0.3f, 0.1f);
    [YamlIgnore] public CodeQueue Typed { get; set; } = new();

    public KeyboardComponent() { }
}
