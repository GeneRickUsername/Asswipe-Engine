using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Holding an item up to the eyes in the running game.</summary>
public sealed class CloseLookPlayTests(CloseLookRun fixture) : IClassFixture<CloseLookRun>
{
    [Fact] public void TheKeyBringsTheItemToTheEyes() { fixture.Run.Assert("load"); fixture.Run.Assert("look.eyes"); fixture.Run.Assert("look.item"); fixture.Run.Assert("look.hand"); }

    [Fact] public void ADevicesScreenIsClickedOnItsGlass() => fixture.Run.Assert("look.click");

    [Fact] public void EscapeBringsTheUsualCameraBack() => fixture.Run.Assert("look.escape");

    [Fact] public void TheDeviceKeyLiftsThePictureInstead() => fixture.Run.Assert("look.lift");

    [Fact] public void AClickDoesNotEndItAndAMoveKeyDoes() { fixture.Run.Assert("tool.looks"); fixture.Run.Assert("tool.click"); fixture.Run.Assert("tool.walks"); }

    [Fact] public void AnItemThatSaysNothingAboutItComesUpToo() => fixture.Run.Assert("plain.looks");
}
