using System.Globalization;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.YAML;
using Asswipe.Shared.YAML.TypeConverter;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.EventEmitters;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.Maps;

/// <summary>Writes the buildings of a town as the map editor saves them: one file for each in <c>Assets/Prototypes/Maps/Houses</c>.</summary>
public static class HouseFiles
{
    public const string Folder = "Maps/Houses";

    private static readonly HashSet<Type> OnOneLine = [typeof(HouseOpening), typeof(HouseStairs), typeof(HouseDormer), typeof(HousePart), typeof(HouseShape), typeof(List<Components.Maps.SettlementStyle>)];

    private static readonly ISerializer Writer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithTypeConverter(new Vector2YamlConverter())
        .WithTypeConverter(new Number(4))
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitDefaults | DefaultValuesHandling.OmitNull)
        .WithEventEmitter(next => new OneLine(next))
        .WithIndentedSequences()
        .Build();

    private static readonly IDeserializer Reader = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithTypeConverter(new Vector2YamlConverter())
        .IgnoreUnmatchedProperties()
        .Build();

    /// <summary>The list item of a prototype file.</summary>
    public static string Write(SettlementBuildingPrototype building)
    {
        var lines = Writer.Serialize(building).TrimEnd().Split('\n');
        return "- type: settlementBuilding\n" + string.Concat(lines.Select(l => "  " + l.TrimEnd('\r') + "\n"));
    }

    public static SettlementBuildingPrototype Read(string yaml) => Reader.Deserialize<List<SettlementBuildingPrototype>>(yaml)[0];

    /// <summary>Writes the file and returns its path.</summary>
    public static string Save(SettlementBuildingPrototype building) => PrototypeFileWriter.Save(Folder, building.ID, Write(building));

    /// <summary>Rounds numbers. It only writes, and takes an argument so that <see cref="PrototypeManager"/>, which makes every converter it can, leaves it alone.</summary>
    private sealed class Number(int digits) : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(float);
        public object ReadYaml(YamlDotNet.Core.IParser parser, Type type, ObjectDeserializer rootDeserializer) => throw new NotSupportedException();
        public void WriteYaml(YamlDotNet.Core.IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
            emitter.Emit(new Scalar(MathF.Round((float)value!, digits).ToString("0.####", CultureInfo.InvariantCulture)));
    }

    private sealed class OneLine(IEventEmitter next) : ChainedEventEmitter(next)
    {
        public override void Emit(MappingStartEventInfo info, YamlDotNet.Core.IEmitter emitter)
        {
            if (OnOneLine.Contains(info.Source.Type)) info.Style = MappingStyle.Flow;
            base.Emit(info, emitter);
        }

        public override void Emit(SequenceStartEventInfo info, YamlDotNet.Core.IEmitter emitter)
        {
            if (OnOneLine.Contains(info.Source.Type)) info.Style = SequenceStyle.Flow;
            base.Emit(info, emitter);
        }
    }
}
