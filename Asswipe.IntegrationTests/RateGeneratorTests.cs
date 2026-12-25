using Asswipe.Client.Audio.Synth;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>A sound that is sped up and slowed down while it goes on, as an engine's is.</summary>
public sealed class RateGeneratorTests
{
    /// <summary>Counts up by one a sample, for a while.</summary>
    private sealed class Ramp(int samples) : ISoundGenerator
    {
        private int _at;

        public bool Render(Span<float> output)
        {
            for (int i = 0; i < output.Length && _at < samples; i++) output[i] += _at++;
            return _at < samples;
        }
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(1f)]
    [InlineData(3f)]
    public void ItGoesAsFastAsItIsTold(float rate)
    {
        var plays = new RateGenerator(new Ramp(100_000)) { Rate = rate };
        plays.Render(new float[512]); // it gets there over one buffer
        var output = new float[512];
        Assert.True(plays.Render(output));
        for (int i = 1; i < output.Length; i++) Assert.Equal(rate, output[i] - output[i - 1], 2);
    }

    [Fact]
    public void ItEndsWithTheSound()
    {
        var plays = new RateGenerator(new Ramp(600)) { Rate = 2f };
        Assert.True(plays.Render(new float[64]));
        int more = 0;
        while (plays.Render(new float[64])) Assert.True(++more < 20);
    }
}
