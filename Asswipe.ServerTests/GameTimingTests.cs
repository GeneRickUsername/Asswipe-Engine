using Asswipe.Engine;
using Asswipe.Shared.Engine;
using Xunit;

namespace Asswipe.ServerTests;

[Collection("Core")]
public sealed class GameTimingTests
{
    [Fact]
    public void AdvanceFrame_UpdatesCurTimeTickAndFrame()
    {
        var timing = new GameTiming();
        Assert.Equal(TimeSpan.Zero, timing.CurTime);
        Assert.Equal(0u, timing.CurTick);
        Assert.Equal(0u, timing.CurFrame);
        Assert.Equal(60, timing.TickRate);

        timing.AdvanceFrame(0.016f);
        timing.AdvanceFrame(0.024f);

        Assert.Equal(2u, timing.CurTick);
        Assert.Equal(2u, timing.CurFrame);
        Assert.InRange(timing.CurTimeSeconds, 0.0399, 0.0401);
        Assert.InRange(timing.CurTime.TotalSeconds, 0.0399, 0.0401);
        Assert.InRange(timing.FrameTimeSeconds, 0.0239f, 0.0241f);
        Assert.True(timing.RealTime >= TimeSpan.Zero);
    }

    [Fact]
    public void Paused_FreezesCurTimeAndTick_WhileCurFrameStillAdvances()
    {
        var timing = new GameTiming();
        timing.AdvanceFrame(0.5f);
        timing.Paused = true;
        timing.AdvanceFrame(0.5f);

        Assert.Equal(1u, timing.CurTick);
        Assert.Equal(2u, timing.CurFrame);
        Assert.InRange(timing.CurTimeSeconds, 0.499, 0.501);

        timing.Paused = false;
        timing.ResetSimTime();
        Assert.Equal(0u, timing.CurTick);
        Assert.Equal(TimeSpan.Zero, timing.CurTime);
    }

    [Fact]
    public void Core_RegistersIGameTiming_AndAdvancesOnTickUpdate()
    {
        using var core = new Core(server: true);
        var resolved = IoCManager.Resolve<IGameTiming>();
        Assert.Same(core.Timing, resolved);

        core.TickUpdate(0.05f);
        Assert.Equal(1u, core.Timing.CurTick);
        Assert.InRange(core.Timing.CurTimeSeconds, 0.0499, 0.0501);
    }
}
