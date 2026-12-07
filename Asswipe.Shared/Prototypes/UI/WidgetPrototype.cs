using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.UI;

/// <summary>
/// Declarative widget blueprint. Spawning one creates an Arch entity per node: the node's
/// <see cref="Components"/> are resolved through the ComponentRegistry exactly like entity prototypes
/// (shorthand name without the "Component" suffix), and <see cref="Children"/> become child widget entities.
/// Behaviour comes entirely from which components are attached; ECS systems do the rest.
///
/// <code>
/// - type: widget
///   id: MenuButton
///   components:
///   - type: WidgetRect
///     size: [280, 44]
///   - type: WidgetPanel
///     color: [0.2, 0.2, 0.2, 1.0]
///     cornerRadius: 6
///   - type: WidgetText
///     text: Button
///   - type: WidgetInteractable
///
/// - type: widget
///   id: MainMenu
///   components: [...]
///   children:
///   - widget: MenuButton          # reuse another prototype...
///     name: PlayButton
///     components:                 # ...and override/add fields per component
///     - type: WidgetText
///       text: Play
///   - components:                 # or define an inline node
///     - type: WidgetText
///       text: v0.1
/// </code>
/// </summary>
public class WidgetPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Optional parent widget prototype whose components/children are inherited.</summary>
    public string? Parent;

    /// <summary>Component entries, each a map with a 'type' key plus field values.</summary>
    public List<Dictionary<string, object>> Components = new();

    public List<WidgetChildEntry> Children = new();
}


