using System.Numerics;
using Asswipe.Client.Graphics.UI;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class IconTests
{
    [Fact]
    public void ATriangleFacingTheCameraIsDrawnInTheMiddle()
    {
        var tri = new IconTriangle(new Vector3(1, 0, -1), new Vector3(-1, 1, 0), new Vector3(0, -1, 1), new Vector3(1, 0, 0));
        var pixels = IsometricIcon.Render(new[] { tri }, 32);
        int middle = (16 * 32 + 16) * 4;

        Assert.Equal(255, pixels[middle + 3]);
        Assert.True(pixels[middle] > 0 && pixels[middle + 1] == 0);
        Assert.Equal(0, pixels[3]); // a corner stays clear
    }
}
