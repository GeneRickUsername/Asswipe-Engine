using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Client.Systems.Movement;

/// <summary>How the player looks at the game: kept between games.</summary>
public sealed class ViewSettings
{
    /// <summary>Out of the character's eyes instead of over the shoulder.</summary>
    public bool FirstPerson { get; set; }

    /// <summary>Where they are kept; tests put it elsewhere.</summary>
    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "view.yml");

    /// <summary>The saved choices, or the defaults when there are none or they can't be read.</summary>
    public static ViewSettings Load(Action<string> warn)
    {
        try
        {
            if (File.Exists(FilePath))
                return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                    .Deserialize<ViewSettings>(File.ReadAllText(FilePath)) ?? new ViewSettings();
        }
        catch (Exception ex) { warn($"Could not read '{FilePath}': {ex.Message}"); }
        return new ViewSettings();
    }

    public void Save(Action<string> warn)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Serialize(this));
        }
        catch (Exception ex) { warn($"Could not save '{FilePath}': {ex.Message}"); }
    }
}
