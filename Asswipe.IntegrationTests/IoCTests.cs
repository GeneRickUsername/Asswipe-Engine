using Asswipe.Engine;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The table of engine objects, which tests fill from several threads.</summary>
public sealed class IoCTests
{
    private sealed class Slot<T>;

    [Fact]
    public void EnginesCanStartAtTheSameTime()
    {
        // Types of their own, so nothing else that runs now sees them.
        var types = new List<Type> { typeof(int) };
        for (int i = 0; i < 400; i++) types.Add(typeof(Slot<>).MakeGenericType(i % 40 == 0 ? typeof(int[]).MakeArrayType(i / 40 + 2) : types[^1]));
        Parallel.ForEach(types.Skip(1), type =>
        {
            for (int i = 0; i < 50; i++) IoCManager.RegisterInstance(type, type);
            Assert.Null(IoCManager.TryResolve<List<Slot<string>>>());
        });
    }
}
