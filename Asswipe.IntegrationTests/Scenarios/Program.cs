
namespace Asswipe.IntegrationTests.Scenarios;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("-probe")) return Probe();
        int at = Array.IndexOf(args, "-scenario");
        string name = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
        ScenarioDriverSystem.Script = name switch
        {
            "balance" => BalanceScenarios.Run(),
            "ragdoll-key" => RagdollKeyScenarios.Run(),
            "ragdoll-bounce" => RagdollBounceScenarios.Run(),
            "beatdown" => BeatdownScenarios.Run(),
            "close-quarters" => CloseQuartersScenarios.Run(),
            "hold-to-strike" => HoldToStrikeScenarios.Run(),
            "combat-pose" => CombatPoseScenarios.Run(),
            "strike-targeting" => StrikeTargetingScenarios.Run(),
            "parry" => ParryScenarios.Run(),
            "fluids" => FluidScenarios.Run(),
            "wounds" => WoundScenarios.Run(),
            "layers" => LayerScenarios.Run(),
            "pain" => PainScenarios.Run(),
            "death" => DeathScenarios.Run(),
            "death-ghost" => DeathGhostScenarios.Run(),
            "crowd" => CrowdScenarios.Run(),
            "corpses" => CorpseScenarios.Run(),
            "sword-belt" => SwordBeltScenarios.Run(),
            "tool-belt" => ToolBeltScenarios.Run(),
            "pose-graph-weapon" => PoseGraphWeaponScenarios.Run(),
            "animation-editor-weapon" => AnimationEditorWeaponScenarios.Run(),
            "weapon-editor-model" => WeaponEditorModelScenarios.Run(),
            "maps" => MapScenarios.Run(),
            "stamps" => StampScenarios.Run(),
            "map-editor" => MapEditorScenarios.Run(),
            "creature-editor" => CreatureEditorScenarios.Run(),
            "creature-body" => CreatureBodyScenarios.Run(),
            "creature-walk" => CreatureWalkScenarios.Run(),
            "skin-fluids" => SkinFluidScenarios.Run(),
            "creature-try" => CreatureTryScenarios.Run(),
            "creature-parts" => CreaturePartsScenarios.Run(),
            "blocks" => BlockScenarios.Run(),
            "breath" => BreathScenarios.Run(),
            "ship" => ShipScenarios.Run(),
            "spin" => SpinScenarios.Run(),
            "float" => FloatScenarios.Run(),
            "float-strikes" => FloatStrikeScenarios.Run(),
            "wind" => WindScenarios.Run(),
            "comm" => CommScenarios.Run(),
            "power" => PowerScenarios.Run(),
            "legs" => LegScenarios.Run(),
            "light" => LightScenarios.Run(),
            "effects" => EffectScenarios.Run(),
            "glass" => GlassScenarios.Run(),
            "glare" => GlareScenarios.Run(),
            "sun" => SunScenarios.Run(),
            "graphics-menu" => GraphicsMenuScenarios.Run(),
            "panel" => PanelScenarios.Run(),
            "chips" => ChipScenarios.Run(),
            "machine-stand" => MachineStandScenarios.Run(),
            "gravity" => GravityScenarios.Run(),
            "planet" => PlanetScenarios.Run(),
            "spaces" => SpaceScenarios.Run(),
            "wormhole" => WormholeScenarios.Run(),
            "sky" => SkyScenarios.Run(),
            "distant" => DistantScenarios.Run(),
            "impact-sounds" => ImpactSoundScenarios.Run(),
            _ => null
        };
        if (ScenarioDriverSystem.Script == null)
        {
            Console.Error.WriteLine($"unknown scenario '{name}'");
            return 2;
        }
        using var app = new ScenarioApp(small: name is "chips" or "machine-stand" or "close-quarters" or "ragdoll-key" or "ragdoll-bounce" or "hold-to-strike" or "stamps" or "map-editor" or "creature-editor" or "creature-parts" or "creature-body" or "creature-walk" or "creature-try" or "skin-fluids" or "crowd" or "layers" or "death-ghost" or "float-strikes");
        app.InitializeAndRun();
        return Report.Fails == 0 ? 0 : 1;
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

