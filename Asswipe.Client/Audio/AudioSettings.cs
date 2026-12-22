using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Client.Audio;

/// <summary>This player's sound and voice chat choices, kept in <c>&lt;user config&gt;/AsswipeEngine/audio.yml</c>.</summary>
public sealed class AudioSettings
{
    /// <summary>The most a volume can be turned up. Everything and effects stop at 1, as recorded.</summary>
    public const float MaxBoost = 2f;

    // ---- volumes, 1 = normal
    public float Master { get; set; } = 1f;
    /// <summary>Everything that isn't a voice.</summary>
    public float Effects { get; set; } = 1f;
    public float Voices { get; set; } = 1f;
    /// <summary>How loud this player is for the others.</summary>
    public float Microphone { get; set; } = 1f;

    // ---- devices, by name; empty for the system's default
    public string OutputDevice { get; set; } = string.Empty;
    public string MicrophoneDevice { get; set; } = string.Empty;

    // ---- voice chat
    public bool Muted { get; set; }
    /// <summary>Talk only while the key is held, instead of whenever there is speech.</summary>
    public bool PushToTalk { get; set; }

    /// <summary>Where they are saved (tests point it elsewhere).</summary>
    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "audio.yml");

    /// <summary>The saved choices, or the defaults when there are none or they can't be read.</summary>
    public static AudioSettings Load(Action<string> warn)
    {
        var settings = new AudioSettings();
        try
        {
            if (File.Exists(FilePath))
                settings = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                    .Deserialize<AudioSettings>(File.ReadAllText(FilePath)) ?? settings;
        }
        catch (Exception ex) { warn($"Could not read '{FilePath}': {ex.Message}"); }
        settings.Clamp();
        return settings;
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

    public void Clamp()
    {
        Master = Limit(Master, 1f);
        Effects = Limit(Effects, 1f);
        Voices = Limit(Voices, MaxBoost);
        Microphone = Limit(Microphone, MaxBoost);
        OutputDevice ??= string.Empty;
        MicrophoneDevice ??= string.Empty;
    }

    private static float Limit(float value, float most) => float.IsFinite(value) ? Math.Clamp(value, 0f, most) : 1f;
}
