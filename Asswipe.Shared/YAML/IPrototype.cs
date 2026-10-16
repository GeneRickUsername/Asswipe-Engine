using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public interface IPrototype
{
    /// <summary>
    /// Unique identifier for this prototype.
    /// </summary>
    [YamlMember(Alias = "id")]
    string ID { get; }
}
