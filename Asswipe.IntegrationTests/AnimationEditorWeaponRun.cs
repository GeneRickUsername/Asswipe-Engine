using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the animation editor weapon scenario once for all its tests.</summary>
public sealed class AnimationEditorWeaponRun
{
    public readonly ScenarioRun Run = new("animation-editor-weapon", ScenarioRun.Timeout(6));
}

