using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Client.Audio.Voice;

/// <summary>This player's voice chat choices, kept in <c>&lt;user config&gt;/AsswipeEngine/voice.yml</c>.</summary>
public sealed class VoiceSettings
{
    public bool Muted { get; set; }
    /// <summary>Talk only while the key is held, instead of whenever there is speech.</summary>
    public bool PushToTalk { get; set; }
    /// <summary>How loud the others are, 0 to 2.</summary>
    public float Volume { get; set; } = 1f;
    /// <summary>The microphone's name; empty for the system's default.</summary>
    public string Device { get; set; } = string.Empty;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "voice.yml");

    /// <summary>The saved choices, or the defaults when there are none or they can't be read.</summary>
    public static VoiceSettings Load(Action<string> warn)
    {
        try
        {
            if (File.Exists(FilePath))
                return new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                    .Deserialize<VoiceSettings>(File.ReadAllText(FilePath)) ?? new VoiceSettings();
        }
        catch (Exception ex) { warn($"Could not read '{FilePath}': {ex.Message}"); }
        return new VoiceSettings();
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
