using System.Numerics;
using Asswipe.Shared.Engine;
using Xunit;

namespace Asswipe.IntegrationTests;

public class SecondOrderDynamicsTests
{
    [Fact]
    public void AShiftedSpringMovesAsOneMeasuredFromAFixedPlace()
    {
        const float step = 1f / 60f;
        var offset = new Vector3(0.2f, 1.4f, 0.3f);
        var from = Vector3.Zero;
        var fixedPlace = new SecondOrderDynamics(4.5f, 0.55f, 1.2f, offset);
        var carried = new SecondOrderDynamics(4.5f, 0.55f, 1.2f, offset);
        for (int i = 0; i < 120; i++)
        {
            // Someone who runs, turns and stops: the spring counts from them.
            var to = from + (i < 80 ? new Vector3(4f, 0f, i < 40 ? 2f : -3f) * step : Vector3.Zero);
            carried.Shift(from - to);
            from = to;
            var expected = fixedPlace.Update(step, from + offset);
            var actual = from + carried.Update(step, offset);
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"{expected} and {actual} after {i} steps");
        }
    }
}
