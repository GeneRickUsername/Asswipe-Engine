using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Prototypes.Audio;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Sound rays shared out over several threads: all of them traced, once each, with the same outcome as on one.</summary>
public sealed class RayWorkersTests
{
    private static readonly AcousticMaterialPrototype Rough = new() { Absorption = new Vector3(0.05f), Scattering = 0.6f };

    [Fact]
    public void EveryItemIsDoneOnceBeforeRunReturns()
    {
        var workers = new RayWorkers(4);
        var times = new int[200];
        Action<int> job = i => Interlocked.Increment(ref times[i]);
        for (int run = 1; run <= 5000; run++)
        {
            // Short and long runs in turn, so threads late for one land in the next.
            int count = run % 2 == 0 ? times.Length : 3;
            Array.Clear(times);
            workers.Run(count, job);
            Assert.All(times.Take(count), t => Assert.Equal(1, t));
            Assert.All(times.Skip(count), t => Assert.Equal(0, t));
        }
    }

    [Fact]
    public void AFailureReachesTheCallerAndTheNextRunStillWorks()
    {
        var workers = new RayWorkers(4);
        Assert.Throws<InvalidOperationException>(() => workers.Run(20, i =>
        {
            if (i == 7) throw new InvalidOperationException();
        }));
        int done = 0;
        workers.Run(20, _ => Interlocked.Increment(ref done));
        Assert.Equal(20, done);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 4)]
    [InlineData(32, 4)]
    public void TheGameKeepsAtLeastHalfTheCpu(int processors, int threads) => Assert.Equal(threads, RayWorkers.Automatic(processors));

    [Fact]
    public void SeveralThreadsHearTheSameAsOne()
    {
        var (aloneRoom, alone) = Listen(null);
        var (sharedRoom, shared) = Listen(new RayWorkers(4));
        Assert.Equal(aloneRoom, sharedRoom);
        for (int i = 0; i < alone.Length; i++)
        {
            Assert.Equal(alone[i].Reverb, shared[i].Reverb);
            Assert.Equal(alone[i].Occluded, shared[i].Occluded);
            Assert.Equal(alone[i].Paths, shared[i].Paths);
        }
    }

    private static (Vector3 Decay, SourceAcoustics[] Heard) Listen(RayWorkers? workers)
    {
        // Every frame's rays are enough to be shared out, not only the first's.
        var settings = new AcousticsPrototype { RaysPerFrame = 48 };
        var scene = BoxScene.Room(new Vector3(20f, 4f, 20f), Rough).Add(new Vector3(0f, 0f, -2f), new Vector3(0.4f, 4f, 16f), Rough);
        Vector3 listener = new(-5f, 0f, 0f);
        var fan = new ListenerFan(settings);
        var heard = Enumerable.Range(0, 6).Select(_ => new SourceAcoustics()).ToArray();
        var solvers = heard.Select(_ => new AcousticSolver(settings)).ToArray();
        Action<int> solve = i => solvers[i].Solve(scene, fan, listener, new Vector3(-8f + 3f * i, 0f, 5f), 1f, 1f / 30f, heard[i]);
        for (int frame = 0; frame < 30; frame++)
        {
            fan.Update(scene, listener, workers);
            if (workers != null) workers.Run(heard.Length, solve);
            else for (int i = 0; i < heard.Length; i++) solve(i);
        }
        return (fan.Room.DecayTime, heard);
    }
}
