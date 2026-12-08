using System.Globalization;
using System.Text;

namespace Asswipe.Shared.Animation;

/// <summary>Writes <see cref="PoseChainPrototype"/>s as YAML (one flow mapping per step, so saved chains diff cleanly).</summary>
public static class PoseChainAuthoring
{
    public const string ChainFolder = "PoseChains";

    public static string ToYaml(PoseChainPrototype chain)
    {
        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.AppendLine("# Authored with the Animation Editor's sequencer. Each step travels into its pose over its own duration.");
        sb.AppendLine("- type: poseChain");
        sb.AppendLine($"  id: \"{chain.ID}\"");
        if (chain.Skeleton.IsValid) sb.AppendLine($"  skeleton: \"{chain.Skeleton.Id}\"");
        sb.AppendLine($"  return: {F(chain.Return)}");
        if (chain.Loop) sb.AppendLine("  loop: true");
        sb.AppendLine("  steps:");
        foreach (var step in chain.Steps)
        {
            sb.Append($"  - {{ pose: \"{step.Pose.Id}\", duration: {F(step.Duration)}");
            if (step.Hold > 0f) sb.Append($", hold: {F(step.Hold)}");
            if (step.Ease != Prototypes.Combat.StepEase.Smooth) sb.Append($", ease: {step.Ease}");
            if (MathF.Abs(step.Weight - 1f) > 1e-4f) sb.Append($", weight: {F(step.Weight)}");
            sb.AppendLine(" }");
        }
        return sb.ToString();
    }

    /// <summary>Writes the chain to <c>&lt;prototypesDirectory&gt;/PoseChains/&lt;id&gt;.yml</c> and returns the path.</summary>
    public static string Save(PoseChainPrototype chain, string prototypesDirectory = "Assets/Prototypes")
    {
        string fileName = PoseAuthoring.SanitizeFileName(chain.ID);
        if (fileName.Length == 0) throw new ArgumentException($"Chain id '{chain.ID}' has no usable file name characters.");
        string directory = Path.GetFullPath(Path.Combine(prototypesDirectory, ChainFolder));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName + ".yml");
        File.WriteAllText(path, ToYaml(chain));
        return path;
    }

    /// <summary>A deep copy (the sequencer edits a copy until it is saved).</summary>
    public static PoseChainPrototype Clone(PoseChainPrototype chain) => new()
    {
        ID = chain.ID,
        Skeleton = chain.Skeleton,
        Return = chain.Return,
        Loop = chain.Loop,
        Steps = chain.Steps.Select(s => new PoseChainStep { Pose = s.Pose, Duration = s.Duration, Hold = s.Hold, Ease = s.Ease, Weight = s.Weight }).ToList(),
    };
}
