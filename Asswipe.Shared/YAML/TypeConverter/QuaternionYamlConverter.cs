using System.Globalization;
using System.Numerics;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public class QuaternionYamlConverter : IYamlTypeConverter
{
    private const float Deg2Rad = MathF.PI / 180f;
    private const float Rad2Deg = 180f / MathF.PI;

    // Nullable too, so optional fields (e.g. PoseBoneEntry channels) can be left out or set to null.
    public bool Accepts(Type type) => type == typeof(Quaternion) || type == typeof(Quaternion?);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (type == typeof(Quaternion?) && parser.Accept<Scalar>(out var nullScalar) && IsNull(nullScalar))
        {
            parser.MoveNext();
            return null!;
        }

        if (!parser.TryConsume<SequenceStart>(out _))
            throw new YamlException("Expected sequence [pitch, yaw, roll] or [x, y, z, w] for Quaternion.");

        var values = new List<float>(4);
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            var scalar = parser.Consume<Scalar>();
            values.Add(float.Parse(scalar.Value, CultureInfo.InvariantCulture));
        }

        if (values.Count == 3)
        {
            // Intrinsic ZYX order (Yaw around Y, then Pitch around X, then Roll around Z)
            // Input order in YAML: [X (Pitch), Y (Yaw), Z (Roll)] in degrees
            float pitch = values[0] * Deg2Rad;
            float yaw = values[1] * Deg2Rad;
            float roll = values[2] * Deg2Rad;

            return Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
        }

        if (values.Count == 4)
        {
            return new Quaternion(values[0], values[1], values[2], values[3]);
        }

        throw new YamlException($"Expected 3 (Euler degrees) or 4 (Quaternion) elements, got {values.Count}.");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        if (value == null)
        {
            emitter.Emit(new Scalar("null"));
            return;
        }

        if (value is Quaternion q)
        {
            // Writes back as clean 3-element Euler degrees [X (Pitch), Y (Yaw), Z (Roll)]
            Vector3 eulerDeg = QuaternionExtensions.ToEulerZYX(q) * Rad2Deg;

            emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, isImplicit: true, SequenceStyle.Flow));
            emitter.Emit(new Scalar(MathF.Round(eulerDeg.X, 4).ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new Scalar(MathF.Round(eulerDeg.Y, 4).ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new Scalar(MathF.Round(eulerDeg.Z, 4).ToString(CultureInfo.InvariantCulture)));
            emitter.Emit(new SequenceEnd());
        }
    }

    private static bool IsNull(Scalar scalar) =>
        scalar.Style == ScalarStyle.Plain && (scalar.Value is "" or "~" or "null" or "Null" or "NULL");
}
