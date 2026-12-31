using Asswipe.Client.Audio;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.UI;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Options > Audio without a screen or a sound device: sliders, saving, and going through the devices.</summary>
[Collection("Game")]
public sealed class AudioSettingsTests
{
    [Fact]
    public void ASliderPicksTheNearestStep()
    {
        var slider = new WidgetSliderComponent { Max = 2f, Step = 0.05f };
        Assert.Equal(1f, slider.ValueAt(0.504f), 4);
        Assert.Equal(0f, slider.ValueAt(-3f));
        Assert.Equal(2f, slider.ValueAt(3f));
        slider.Value = 0.5f;
        Assert.Equal(0.25f, slider.Fraction, 4);
    }

    [Fact]
    public void SettingsAreSavedAndKeptWithinRange()
    {
        string before = AudioSettings.FilePath;
        AudioSettings.FilePath = Path.Combine(Path.GetTempPath(), $"asswipe-audio-{Guid.NewGuid():N}.yml");
        try
        {
            void Fail(string message) => Assert.Fail(message);
            Assert.Equal(1f, AudioSettings.Load(Fail).Master);
            Assert.False(AudioSettings.Load(Fail).PushToTalk);
            new AudioSettings { Master = 0.4f, Voices = 1.5f, Effects = 9f, OutputDevice = "Headset: \"USB\" #2", Muted = true }.Save(Fail);
            var read = AudioSettings.Load(Fail);
            Assert.Equal((0.4f, 1.5f, 1f), (read.Master, read.Voices, read.Effects));
            Assert.Equal("Headset: \"USB\" #2", read.OutputDevice);
            Assert.True(read.Muted);
        }
        finally
        {
            File.Delete(AudioSettings.FilePath);
            AudioSettings.FilePath = before;
        }
    }

    [Fact]
    public void DevicesGoRoundThroughTheDefault()
    {
        string[] devices = ["A", "B"];
        Assert.Equal("A", AudioMenuSystem.Neighbour(devices, "", 1));
        Assert.Equal("", AudioMenuSystem.Neighbour(devices, "B", 1));
        Assert.Equal("B", AudioMenuSystem.Neighbour(devices, "", -1));
        Assert.Equal("A", AudioMenuSystem.Neighbour(devices, "unplugged", 1));
        Assert.Equal("", AudioMenuSystem.Neighbour([], "unplugged", 1));
    }
}
