using System.Numerics;

using YamlDotNet.Core.Events;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML.TypeConverter;

public class Vector3YamlConverter : IYamlTypeConverter
{
    // Nullable too, so optional fields (e.g. PoseBoneEntry channels) can be left out or set to null.
    public bool Accepts(Type type) => type == typeof(Vector3) || type == typeof(Vector3?);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (type == typeof(Vector3?) && parser.Accept<Scalar>(out var nullScalar) && IsNull(nullScalar))
        {
            parser.MoveNext();
            return null!;
        }

        if (parser.TryConsume<SequenceStart>(out _))
        {
            float x = float.Parse(parser.Consume<Scalar>().Value);
            float y = float.Parse(parser.Consume<Scalar>().Value);
            float z = float.Parse(parser.Consume<Scalar>().Value);
            parser.Consume<SequenceEnd>();
            return new Vector3(x, y, z);
        }

        throw new YamlException("Expected sequence for Vector3 [x, y, z]");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value == null)
        {
            emitter.Emit(new Scalar("null"));
            return;
        }

        if (value is Vector3 v)
        {
            emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow));
            emitter.Emit(new Scalar(v.X.ToString()));
            emitter.Emit(new Scalar(v.Y.ToString()));
            emitter.Emit(new Scalar(v.Z.ToString()));
            emitter.Emit(new SequenceEnd());
        }
    }

    private static bool IsNull(Scalar scalar) =>
        scalar.Style == ScalarStyle.Plain && (scalar.Value is "" or "~" or "null" or "Null" or "NULL");
}
