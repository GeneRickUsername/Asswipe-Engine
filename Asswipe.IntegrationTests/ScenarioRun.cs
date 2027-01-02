using System.Diagnostics;
using Asswipe.IntegrationTests.Scenarios;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Runs one scenario of the real game in a child process (a ScenarioApp: client, assets, physics) and collects the
/// <c>RESULT</c> lines it prints. Without a display it runs under <c>xvfb-run</c> when that is installed.
/// Concurrency across parallel xUnit fixtures is bounded so rendering scenarios never starve a software GPU.
/// </summary>
public sealed class ScenarioRun
{
    private static readonly bool IsSoftwareVulkan =
        (Environment.GetEnvironmentVariable("VK_ICD_FILENAMES") ?? "").Contains("lvp", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE"), "1", StringComparison.Ordinal);

    private static readonly int MaxParallel =
        int.TryParse(Environment.GetEnvironmentVariable("INTEGRATION_PARALLEL"), out int p) && p > 0
            ? p
            : Math.Clamp(Environment.ProcessorCount / 2, 2, IsSoftwareVulkan ? 4 : 6);

    private static readonly SemaphoreSlim SimGate = new(MaxParallel, MaxParallel);
    private static readonly SemaphoreSlim RenderGate = new(IsSoftwareVulkan ? 1 : Math.Min(2, MaxParallel), IsSoftwareVulkan ? 1 : Math.Min(2, MaxParallel));
    private static readonly Dictionary<string, bool> ScenarioRenders =
        ScenarioRegistry.All().ToDictionary(s => s.Name, s => s.Renders, StringComparer.Ordinal);

    public readonly Dictionary<string, (bool Pass, string Detail)> Results = new(StringComparer.Ordinal);
    public readonly string Output;
    public readonly int ExitCode;

    public ScenarioRun(string scenario, TimeSpan timeout)
    {
        bool renders = ScenarioRenders.TryGetValue(scenario, out bool r) && r;
        if (renders) RenderGate.Wait();
        SimGate.Wait();
        try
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
        finally
        {
            SimGate.Release();
            if (renders) RenderGate.Release();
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

