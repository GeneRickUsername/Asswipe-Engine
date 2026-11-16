using System.Numerics;
using YamlDotNet.Core.Events;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML.TypeConverter;

public class Vector4YamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(Vector4);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (parser.TryConsume<SequenceStart>(out _))
        {
            float x = float.Parse(parser.Consume<Scalar>().Value);
            float y = float.Parse(parser.Consume<Scalar>().Value);
            float z = float.Parse(parser.Consume<Scalar>().Value);
            float w = float.Parse(parser.Consume<Scalar>().Value);
            parser.Consume<SequenceEnd>();
            return new Vector4(x, y, z, w);
        }

        throw new YamlException("Expected sequence for Vector4 [x, y, z, w]");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value is Vector4 v)
        {
            emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow));
            emitter.Emit(new Scalar(v.X.ToString()));
            emitter.Emit(new Scalar(v.Y.ToString()));
            emitter.Emit(new Scalar(v.Z.ToString()));
            emitter.Emit(new Scalar(v.W.ToString()));
            emitter.Emit(new SequenceEnd());
        }
    }
}