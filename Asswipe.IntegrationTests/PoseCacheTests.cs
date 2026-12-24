using Asswipe.Engine;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Client.Systems.Animation;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The pose cache systems get through <c>[Dependency]</c> is Core's, whatever other caches exist.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class PoseCacheTests
{
    [Fact]
    public void AnimationSystemLeavesTheSharedCacheRegistered()
    {
        var core = new Core();
        core.PoseCache.Register(new PosePrototype { ID = "Test_Pose" });

        // SystemRegistry constructs systems like this; AnimationEvaluationSystem makes its own cache without poses.
        InjectionContext.SuppressAutoInject = true;
        try { _ = new AnimationEvaluationSystem(); }
        finally { InjectionContext.SuppressAutoInject = false; }

        var injected = IoCManager.Resolve<PoseCache>();
        Assert.Same(core.PoseCache, injected);
        Assert.Contains("Test_Pose", injected.EnumerateIds());
    }

    [Fact]
    public void CacheWithoutPosesListsNone()
    {
        var empty = new PoseCache(null);
        Assert.Empty(empty.EnumerateIds());
        Assert.False(empty.TryGet("Test_Pose", out _));
    }
}
