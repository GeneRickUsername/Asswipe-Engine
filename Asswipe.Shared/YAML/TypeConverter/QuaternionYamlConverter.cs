using System.Numerics;

using YamlDotNet.Core.Events;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public class QuaternionYamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(Quaternion);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (parser.TryConsume<SequenceStart>(out _))
        {
            float x = float.Parse(parser.Consume<Scalar>().Value);
            float y = float.Parse(parser.Consume<Scalar>().Value);
            float z = float.Parse(parser.Consume<Scalar>().Value);
            float w = float.Parse(parser.Consume<Scalar>().Value);
            parser.Consume<SequenceEnd>();
            return new Quaternion(x, y, z, w);
        }

        throw new YamlException("Expected sequence [x, y, z, w] for Quaternion.");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value is Quaternion q)
        {
            emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow));
            emitter.Emit(new Scalar(q.X.ToString()));
            emitter.Emit(new Scalar(q.Y.ToString()));
            emitter.Emit(new Scalar(q.Z.ToString()));
            emitter.Emit(new Scalar(q.W.ToString()));
            emitter.Emit(new SequenceEnd());
        }
    }
}
