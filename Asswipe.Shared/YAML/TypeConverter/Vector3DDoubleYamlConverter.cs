using System.Globalization;
using Silk.NET.Maths;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using Scalar = YamlDotNet.Core.Events.Scalar;

namespace Asswipe.Shared.YAML.TypeConverter;

public class Vector3DDoubleYamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(Vector3D<double>);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (parser.TryConsume<SequenceStart>(out _))
        {
            double x = double.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
            double y = double.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
            double z = double.Parse(parser.Consume<Scalar>().Value, CultureInfo.InvariantCulture);
            parser.Consume<SequenceEnd>();
            return new Vector3D<double>(x, y, z);
        }

        throw new YamlException("Expected sequence for Vector3D<double> [x, y, z]");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value is Vector3D<double> v)
        {
            emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow));
            emitter.Emit(new Scalar(v.X.ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new Scalar(v.Y.ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new Scalar(v.Z.ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new SequenceEnd());
        }
    }
}

