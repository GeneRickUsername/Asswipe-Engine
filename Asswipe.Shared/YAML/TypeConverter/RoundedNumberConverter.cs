using System.Globalization;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML.TypeConverter;

/// <summary>Rounds the numbers that an editor saves. It only writes, and takes an argument so that <see cref="PrototypeManager"/>, which makes every converter it can, leaves it alone.</summary>
internal sealed class RoundedNumberConverter(int digits) : IYamlTypeConverter
{
    private readonly string _format = digits > 0 ? "0." + new string('#', digits) : "0";
    public bool Accepts(Type type) => type == typeof(float);
    public object ReadYaml(YamlDotNet.Core.IParser parser, Type type, ObjectDeserializer rootDeserializer) => throw new NotSupportedException();
    public void WriteYaml(YamlDotNet.Core.IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        float rounded = MathF.Round((float)value!, digits);
        if (rounded == 0f) rounded = 0f; // avoid "-0"
        emitter.Emit(new Scalar(rounded.ToString(_format, CultureInfo.InvariantCulture)));
    }
}
