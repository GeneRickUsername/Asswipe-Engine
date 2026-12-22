using Asswipe.Shared.Maps;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The map file format on its own: reading, writing and the shipped maps.</summary>
public sealed class MapFormatTests
{
    private const string Sample = """
        meta: { format: 3, nextUid: 9 }
        entities:
        - proto: MapSettings
          entities:
          - uid: 1
            components:
            - { type: MapInfo, name: "Two words, \"quoted\"", killHeight: -12.5 }
        - proto: MapBrush
          entities:
          - uid: 4
            components:
            - { type: Transform, position: [1, 2, 3] }
            - { type: SomethingUnknown, nested: { list: [a, "b c"], flag: true } }
          - uid: 2
        """;

    [Fact]
    public void WritingAndReadingKeepsEveryOverride()
    {
        var first = MapSerializer.Parse(Sample);
        string written = MapSerializer.Write(first);
        var second = MapSerializer.Parse(written);

        Assert.Equal(9, second.NextUid);
        Assert.Equal(new[] { 1, 2, 4 }, second.Entities.Select(e => e.Uid).OrderBy(u => u));
        Assert.Equal("Two words, \"quoted\"", second.Name);
        Assert.Contains("{ type: SomethingUnknown, nested: { list: [a, \"b c\"], flag: true } }", written);
        Assert.Equal(written, MapSerializer.Write(second));
    }

    [Fact]
    public void UidsAreNeverHandedOutTwice()
    {
        var doc = MapSerializer.Parse(Sample);
        doc.Remove(4);
        Assert.Equal(9, MapSerializer.Parse(MapSerializer.Write(doc)).Add("MapBrush").Uid);
        Assert.Throws<InvalidDataException>(() => MapSerializer.Parse("entities:\n- proto: Light\n  entities:\n  - uid: 1\n  - uid: 1\n"));
    }

    [Fact]
    public void Format2IsRefused() => Assert.Throws<InvalidDataException>(() => MapSerializer.Parse("meta:\n  format: 2\ngeometry: []\n"));

    [Fact]
    public void ShippedMapsAreFormat3()
    {
        var maps = Directory.GetFiles(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Maps"), "*.yml");
        Assert.NotEmpty(maps);
        foreach (string path in maps)
        {
            var doc = MapSerializer.Load(path);
            Assert.Equal(MapDocument.CurrentFormat, doc.Format);
            Assert.NotEmpty(doc.Entities);
            Assert.True(doc.NextUid > doc.Entities.Max(e => e.Uid), path);
        }
    }
}
