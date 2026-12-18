using System.Diagnostics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Runs one scenario of the real game in a child process (a ScenarioApp: client, assets, physics) and collects the
/// <c>RESULT</c> lines it prints. Without a display it runs under <c>xvfb-run</c> when that is installed.
/// </summary>
public sealed class ScenarioRun
{
    public readonly Dictionary<string, (bool Pass, string Detail)> Results = new(StringComparer.Ordinal);
    public readonly string Output;
    public readonly int ExitCode;

    public ScenarioRun(string scenario, TimeSpan timeout)
    {
        string dll = typeof(ScenarioRun).Assembly.Location;
        string root = RepositoryRoot();
        bool headless = OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && OnPath("xvfb-run");
        var info = headless
            ? new ProcessStartInfo("xvfb-run", $"-a -s \"-screen 0 1330x770x24\" dotnet \"{dll}\" -scenario {scenario}")
            : new ProcessStartInfo("dotnet", $"\"{dll}\" -scenario {scenario}");
        info.WorkingDirectory = root;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;

        var output = new System.Text.StringBuilder();
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            ExitCode = -1;
        }
        else
        {
            process.WaitForExit();
            ExitCode = process.ExitCode;
        }
        Output = output.ToString();

        foreach (var line in Output.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (!text.StartsWith("RESULT ", StringComparison.Ordinal)) continue;
            var parts = text.Split(' ', 4);
            if (parts.Length < 3) continue;
            Results[parts[1]] = (parts[2] == "PASS", parts.Length > 3 ? parts[3] : "");
        }
    }

    /// <summary>
    /// How long a scenario may run: <paramref name="defaultMinutes"/>, or INTEGRATION_TIMEOUT_MINUTES when set (a slow
    /// runner, or ragdoll scenarios that need longer to play out).
    /// </summary>
    public static TimeSpan Timeout(double defaultMinutes) =>
        TimeSpan.FromMinutes(double.TryParse(Environment.GetEnvironmentVariable("INTEGRATION_TIMEOUT_MINUTES"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? minutes : defaultMinutes);

    /// <summary>Asserts one check passed, with its detail and the run's narration on failure.</summary>
    public void Assert(string id)
    {
        if (!Results.TryGetValue(id, out var result))
            Xunit.Assert.Fail($"'{id}' never ran (exit {ExitCode}).\n{Tail()}");
        Xunit.Assert.True(result.Pass, $"{id}: {result.Detail}\n{Tail()}");
    }

    private string Tail()
    {
        var lines = Output.Split('\n').Where(l => l.StartsWith("RESULT", StringComparison.Ordinal) || l.StartsWith("  ", StringComparison.Ordinal) || l.Contains("SCENARIO")
            || l.Contains("Exception", StringComparison.Ordinal) || l.Contains("rror", StringComparison.Ordinal)).TakeLast(40);
        return string.Join('\n', lines);
    }

    public static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.GetFiles("*.slnx").Length > 0 && Directory.Exists(Path.Combine(dir.FullName, "Assets"))) return dir.FullName;
        return Directory.GetCurrentDirectory();
    }

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => File.Exists(Path.Combine(d, tool)));
}

/// <summary>Runs the balance scenario once for all the balance tests.</summary>
public sealed class BalanceRun
{
    public readonly ScenarioRun Run = new("balance", ScenarioRun.Timeout(25));
}

/// <summary>
/// The active-ragdoll balance (Capture Point stepping, impact compliance, fall and recovery) in the real game: a foe in
/// the Arena is hit and has to deal with it.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class BalanceTests : IClassFixture<BalanceRun>
{
    private readonly ScenarioRun _run;
    public BalanceTests(BalanceRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void LightTapDoesNotStumble() { _run.Assert("tap.no-stumble"); _run.Assert("tap.upright"); }

    [Fact] public void SolidBlowStumblesIntoCatchSteps() { _run.Assert("solid.stumbles"); _run.Assert("solid.steps"); }

    [Fact] public void SolidBlowComesToRestOnItsFeet() { _run.Assert("solid.caught"); _run.Assert("solid.legs-hold"); }

    [Fact] public void MusclesDampTheBlowWhileTheCoMIsInTheSupportPrism() => _run.Assert("solid.damped-in-support");
    [Fact] public void BalanceHandsTheLimbsBackToAnimation() => _run.Assert("solid.chains-released");

    [Fact] public void StruckLimbGoesCompliant() => _run.Assert("kick.compliance");

    [Fact] public void ThighKickStepsAndStaysUp() { _run.Assert("kick.steps"); _run.Assert("kick.stays-up"); }

    [Fact] public void KnockdownBlowKeepsStepping() => _run.Assert("knockdown.keeps-stepping");

    [Fact] public void KnockdownBlowRecoversOrGetsUp() => _run.Assert("knockdown.recovers");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Runs the fluids scenario once for all the fluid tests.</summary>
public sealed class FluidRun
{
    public readonly ScenarioRun Run = new("fluids", ScenarioRun.Timeout(12));
}

/// <summary>Blood in the real game: drops pooling where they land, tiny puddles drying up, fluid on the skin.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class FluidTests : IClassFixture<FluidRun>
{
    private readonly ScenarioRun _run;
    public FluidTests(FluidRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void FluidEffectsLoadFromYaml() => _run.Assert("effects.loaded");

    [Fact] public void NutrientsMakeBloodFromWater() => _run.Assert("effects.regen");

    [Fact] public void NutrientsHealHurtLimbs() => _run.Assert("effects.heal");

    [Fact] public void DirectedEffectSkipsEntityWithoutTheComponent() => _run.Assert("effects.directed");

    [Fact] public void PlainFluidContainerDoesNotMetabolize() => _run.Assert("effects.containers-only");

    [Fact] public void StomachContainerIsAttachedToItsOrgan() => _run.Assert("leak.attached");

    [Fact] public void TornStomachLeaksIntoTheBlood() => _run.Assert("leak.into-blood");

    [Fact] public void AcidInTheBloodHurtsAndDamagesOrgans() => _run.Assert("leak.acid-hurts");

    [Fact] public void BloodDropsPoolAndVanishOnLanding() { _run.Assert("drops.emitted"); _run.Assert("drops.pool"); _run.Assert("drops.vanish"); }

    [Fact] public void TinyPuddlesEvaporate() { _run.Assert("puddles.tiny-evaporate"); _run.Assert("puddles.big-stay"); }

    [Fact] public void SkinFluidIsAmountInBAndTypeInA() { _run.Assert("skin.painted"); _run.Assert("skin.channels"); }

    [Fact] public void SkinFluidFillsToCapacityAndOverflowsAsDrops() { _run.Assert("skin.fills-to-capacity"); _run.Assert("skin.overflow-drops"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Runs the wounds scenario once for all the wound tests.</summary>
public sealed class WoundRun
{
    public readonly ScenarioRun Run = new("wounds", TimeSpan.FromMinutes(12));
}

/// <summary>Pressing a wound in a fight: the press owns the arms over the guard and the punches, and tucks the hurt arm in.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class WoundTests : IClassFixture<WoundRun>
{
    private readonly ScenarioRun _run;
    public WoundTests(WoundRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void PressingWinsOverCombatArms() { _run.Assert("press.in-fight"); _run.Assert("press.owns-arms"); _run.Assert("press.holds-wound"); }

    [Fact] public void PressingTucksTheHurtArm() => _run.Assert("press.tucks-arm");

    [Fact] public void LettingGoGivesTheArmsBack() => _run.Assert("press.lets-go");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Runs the beatdown scenario once for all the beatdown tests.</summary>
public sealed class BeatdownRun
{
    public readonly ScenarioRun Run = new("beatdown", ScenarioRun.Timeout(12));
}

/// <summary>Aggressive enemy brains: they kick a fighter on the floor (the player or their own ally) and turn on an ally that strikes them.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class BeatdownTests : IClassFixture<BeatdownRun>
{
    private readonly ScenarioRun _run;
    public BeatdownTests(BeatdownRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithFoes() { _run.Assert("arena"); _run.Assert("foes"); }

    [Fact] public void FoeKeepsItsDistance() { _run.Assert("keep.backs-off"); _run.Assert("keep.distance"); _run.Assert("keep.steps-in"); }

    [Fact] public void FoeBeatsDownThePlayer() { _run.Assert("player.targeted"); _run.Assert("player.closes-in"); _run.Assert("player.kicked"); _run.Assert("player.stays-up"); }

    [Fact] public void BeatdownKicksLand() => _run.Assert("player.lands");

    [Fact] public void FoeBeatsDownADownedAlly() { _run.Assert("ally.targeted"); _run.Assert("ally.kicked"); }

    [Fact] public void FoeLeavesAnAllyBeOnceItIsUp() => _run.Assert("ally.spared-when-up");

    [Fact] public void AllyThatStrikesBecomesATarget() => _run.Assert("grudge.turns");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>Runs the pain scenario once for all the pain tests.</summary>
public sealed class PainRun
{
    public readonly ScenarioRun Run = new("pain", ScenarioRun.Timeout(12));
}

/// <summary>Pain, knockouts and low oxygen in the real game: the rolls set the states, the states change the body.</summary>
[Trait("Category", "Integration")]
[Collection("Game")] // one game at a time: two at once on a software renderer starve each other (and the balance timing)
public sealed class PainTests : IClassFixture<PainRun>
{
    private readonly ScenarioRun _run;
    public PainTests(PainRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void SmallBlowNeverRolls() => _run.Assert("small.no-roll");

    [Fact] public void PainSlowsTheBodyButItStaysUp() { _run.Assert("pain.rolled"); _run.Assert("pain.slower"); _run.Assert("pain.stays-up"); _run.Assert("pain.ends"); }

    [Fact] public void KnockoutBalancesOnFadingMuscleThenFallsAndStaysDown() { _run.Assert("ko.rolled"); _run.Assert("ko.balances"); _run.Assert("ko.arms-do-nothing"); _run.Assert("ko.muscle-fades"); _run.Assert("ko.falls-and-stays"); _run.Assert("ko.stays-down"); }

    [Fact] public void WakingBodyGetsUp() => _run.Assert("ko.wakes-and-gets-up");

    [Fact] public void LowOxygenRollsEveryTenSeconds() => _run.Assert("oxygen.rolls-every-10s");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}


/// <summary>Runs the death scenario once for all the death tests.</summary>
public sealed class DeathRun
{
    public readonly ScenarioRun Run = new("death", ScenarioRun.Timeout(12));
}

/// <summary>
/// Death in the real game: the brain at 0% is the one death, oxygen is the share of the bloodstream that carries it, organs
/// starve and are worn by overpressure, pain shock slows them, the stomach and liver work the fluids, the limbs run on the
/// blood's oxygen, and a dead player flies as a ghost.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class DeathTests : IClassFixture<DeathRun>
{
    private readonly ScenarioRun _run;
    public DeathTests(DeathRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); }

    [Fact] public void TheBrainAtZeroIsTheOneDeathAndItIsPermanent() { _run.Assert("brain.alive"); _run.Assert("brain.zero-kills"); _run.Assert("brain.permanent"); _run.Assert("brain.restore-revives"); }

    [Fact] public void NothingElseKillsDirectly() => _run.Assert("death.no-direct-cause");

    [Fact] public void NothingBleedsWhenTheBloodIsGone() => _run.Assert("bleeding.stops-with-no-blood");

    [Fact] public void StarvedOrgansEndInTheBrain() => _run.Assert("starvation.kills-through-the-brain");

    [Fact] public void DilutedBloodSuffocates() { _run.Assert("oxygen.dilution-suffocates"); _run.Assert("oxygen.recovers"); }

    [Fact] public void PainShockCutsOrganEfficiencyOnly() { _run.Assert("shock.cuts-efficiency"); _run.Assert("shock.ends-with-pain"); }

    [Fact] public void OverpressureHurtsOrgansAndLimbsPastAFewHundredMillilitres() { _run.Assert("overpressure.little-is-fine"); _run.Assert("overpressure.litres-hurt-organs"); _run.Assert("overpressure.hurts-limbs"); }

    [Fact] public void StomachDigestsAndKeepsTheAcidInside() { _run.Assert("stomach.digests-into-nutrients"); _run.Assert("stomach.keeps-the-acid-inside"); _run.Assert("stomach.destroyed-does-nothing"); }

    [Fact] public void LiverFiltersToxinsAndSpillsThem() { _run.Assert("liver.filters-and-spills"); _run.Assert("liver.destroyed-filters-nothing"); }

    [Fact] public void LimbsRunOnTheBloodsOxygen() { _run.Assert("limbs.component"); _run.Assert("limbs.attack-costs-linear"); _run.Assert("limbs.mashing-winds-them"); _run.Assert("limbs.organs-served-first"); _run.Assert("limbs.rest-recovers"); }

    [Fact] public void DeadPlayerBecomesAGhostCamera() { _run.Assert("ghost.off-while-alive"); _run.Assert("ghost.on-when-dead"); _run.Assert("ghost.off-after-revive"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}
