using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.BufferedDeserialization;
using YamlDotNet.Serialization.BufferedDeserialization.TypeDiscriminators;

namespace Asswipe.Shared.YAML;

/// <summary>
/// Marks an abstract data class whose subclasses are picked in YAML by a <c>type</c> key naming the subclass, like SS14's
/// <c>!type:</c> tags (which don't survive the prototype loader's round trip, so a key is used instead):
/// <code>
/// effects:
/// - type: HealBody
///   rate: 0.3
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class YamlPolymorphicAttribute : Attribute
{
    public const string Key = "type";

    /// <summary>Registers every <see cref="YamlPolymorphicAttribute"/> base in the loaded assemblies with the deserializer.</summary>
    public static DeserializerBuilder Register(DeserializerBuilder builder)
    {
        var types = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => { try { return a.GetTypes(); } catch { return Type.EmptyTypes; } })
            .ToList();
        var bases = types.Where(t => t.IsClass && t.GetCustomAttribute<YamlPolymorphicAttribute>() != null).ToList();
        if (bases.Count == 0) return builder;

        return builder.WithTypeDiscriminatingNodeDeserializer(options =>
        {
            foreach (var root in bases)
            {
                var map = new Dictionary<string, Type>(StringComparer.Ordinal);
                foreach (var t in types)
                    if (!t.IsAbstract && t.IsClass && root.IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                        map[t.Name] = t;
                options.AddTypeDiscriminator(new KeyValueTypeDiscriminator(root, Key, map));
            }
        });
    }
}
