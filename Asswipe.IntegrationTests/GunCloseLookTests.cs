using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Guns brought up to the eyes in the running game, and worked with the mouse.</summary>
public sealed class GunCloseLookTests(GunCloseLookRun fixture) : IClassFixture<GunCloseLookRun>
{
    [Fact] public void TheKitHasMagazines() { fixture.Run.Assert("load"); fixture.Run.Assert("kit"); }

    [Fact] public void VSwitchesToFirstPersonAndIsKept() => fixture.Run.Assert("first-person");

    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    public void ThePartsAreDragged(string id)
    {
        foreach (var check in new[] { "raised", "hands", "free", "stays", "sights", "reticle", "let-go", "safety", "racked", "tugged", "taken", "waits", "put-in" }) fixture.Run.Assert($"{id}.{check}");
    }

    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    [InlineData("ColtPython")]
    public void OneInTheHandGoesInForTheOneInTheGun(string id)
    {
        foreach (var check in new[] { "raised", "swapped", "lowered" }) fixture.Run.Assert($"{id}.{check}");
    }

    [Fact] public void TheRevolverIsCockedOpenedAndEmptied()
    {
        foreach (var check in new[] { "raised", "hands", "free", "stays", "sights", "reticle", "let-go", "cocked", "opened", "closed" }) fixture.Run.Assert($"ColtPython.{check}");
    }

    [Fact] public void AGunInTheLeftHandIsWorkedByTheRight()
    {
        foreach (var check in new[] { "raised", "hands", "taken", "switched" }) fixture.Run.Assert($"Left.{check}");
    }

    [Theory]
    [InlineData("KnifeItem")]
    [InlineData("SwordItem")]
    public void AnythingInTheActiveHandComesUp(string id) => fixture.Run.Assert($"{id}.raised");
}
