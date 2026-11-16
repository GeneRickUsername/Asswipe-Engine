using YamlDotNet.Core.Events;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML.TypeConverter;

public class ProtoIdYamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ProtoId<>);
    }

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        var scalar = parser.Consume<Scalar>();

        if (string.IsNullOrEmpty(scalar.Value) || scalar.Value == "null")
            return Activator.CreateInstance(type, (string?)null)!;

        return Activator.CreateInstance(type, scalar.Value)!;
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value == null)
        {
            emitter.Emit(new Scalar(string.Empty));
            return;
        }

        var idProperty = type.GetProperty("Id")?.GetValue(value) as string ?? string.Empty;
        emitter.Emit(new Scalar(idProperty));
    }
}