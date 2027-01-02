
using System.Reflection;
using Asswipe.Engine;
using Xunit;

namespace Asswipe.IntegrationTests.Scenarios;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("-probe")) return Probe();
        int shardAt = Array.IndexOf(args, "-shard-filter");
        if (shardAt >= 0 && shardAt + 2 < args.Length
            && int.TryParse(args[shardAt + 1], out int shardIndex)
            && int.TryParse(args[shardAt + 2], out int shardCount)
            && shardCount > 0 && shardIndex >= 0 && shardIndex < shardCount)
            return PrintShardFilter(shardIndex, shardCount);

        int at = Array.IndexOf(args, "-scenario");
        string name = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
        var found = ScenarioRegistry.All().Where(s => s.Name == name).ToArray();
        if (found.Length != 1)
        {
            Console.Error.WriteLine(found.Length == 0
                ? $"unknown scenario '{name}'"
                : $"scenario '{name}' is claimed by {string.Join(", ", found.Select(s => s.Type.Name))}");
            return 2;
        }
        EngineClass.SuppressInfoLogs = Environment.GetEnvironmentVariable("SCENARIO_VERBOSE") != "1";
        ScenarioDriverSystem.Script = found[0].Run();
        using var app = new ScenarioApp(small: found[0].Small, renders: found[0].Renders);
        app.InitializeAndRun();
        return Report.Fails == 0 ? 0 : 1;
    }

    /// <summary>
    /// Prints a balanced <c>dotnet test --filter</c> expression assigning every xUnit test class in this assembly to
    /// exactly one shard in <c>[0, shardCount)</c>, distributing heavy rendering scenarios evenly across shards.
    /// </summary>
    private static int PrintShardFilter(int shardIndex, int shardCount)
    {
        bool skipRender = string.Equals(Environment.GetEnvironmentVariable("INTEGRATION_SKIP_RENDER"), "1", StringComparison.OrdinalIgnoreCase);
        var asm = typeof(Program).Assembly;
        var rendersByRunType = new Dictionary<Type, bool>();
        var scenariosByName = ScenarioRegistry.All().ToDictionary(s => s.Name, s => s.Renders, StringComparer.Ordinal);
        foreach (var t in asm.GetTypes())
        {
            if (!t.IsClass || t.IsAbstract || !t.Name.EndsWith("Run", StringComparison.Ordinal)) continue;
            // Match fixture type (e.g. EffectRun -> "effects", SkinFluidRun -> "skin-fluids", GlareRun -> "glare")
            string stem = t.Name[..^3];
            bool renders = scenariosByName.Any(kv =>
            {
                if (!kv.Value) return false;
                string key = kv.Key.Replace("-", "", StringComparison.Ordinal);
                return key.Equals(stem, StringComparison.OrdinalIgnoreCase)
                    || key.Equals(stem + "s", StringComparison.OrdinalIgnoreCase);
            });
            rendersByRunType[t] = renders;
        }

        // Collect every test class (any type with a [Fact] or [Theory] method).
        var classes = asm.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Any(m => m.GetCustomAttributes<FactAttribute>(inherit: true).Any()))
            .Select(t =>
            {
                var fixtures = t.GetInterfaces()
                    .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IClassFixture<>))
                    .Select(i => i.GetGenericArguments()[0])
                    .ToArray();
                bool isRender = fixtures.Any(f => rendersByRunType.TryGetValue(f, out bool r) && r);
                int weight = fixtures.Length == 0 ? 0 : (isRender ? 2 : 1);
                return (Type: t, Weight: weight, IsRender: isRender);
            })
            .Where(x => !skipRender || !x.IsRender)
            .OrderByDescending(x => x.Weight)
            .ThenBy(x => x.Type.FullName, StringComparer.Ordinal)
            .ToArray();

        var selected = new List<string>();
        for (int i = 0; i < classes.Length; i++)
        {
            if (i % shardCount == shardIndex)
                selected.Add($"FullyQualifiedName~{classes[i].Type.FullName}.");
        }
        Console.WriteLine(string.Join('|', selected));
        return 0;
    }

    /// <summary>Checks the machine can open the game's window (GLFW on the current display), and says why not.</summary>
    private static unsafe int Probe()
    {
        Console.WriteLine($"DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")} WAYLAND_DISPLAY={Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")}");
        try
        {
            var glfw = Silk.NET.GLFW.Glfw.GetApi();
            bool ok = glfw.Init();
            var code = glfw.GetError(out byte* description);
            Console.WriteLine($"glfwInit {(ok ? "ok" : "FAILED")} {code} {(description != null ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)description) : "")}");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("GLFW load failed: " + ex);
            return 1;
        }
    }
}

