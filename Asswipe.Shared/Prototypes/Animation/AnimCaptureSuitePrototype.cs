using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>
/// Data-driven reference capture suite (<c>- type: animCaptureSuite</c>) used by
/// <c>Asswipe.Client --capture-suite &lt;SuiteId&gt; &lt;outDir&gt;</c> to capture multi-angle procedural animation sheets
/// without hardcoding shot lists in C#.
/// </summary>
public sealed class AnimCaptureSuitePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Settle frames rendered per shot before saving the swapchain PNG.</summary>
    public int WaitFrames = 18;

    /// <summary>Ordered camera and pose shots captured by this suite.</summary>
    public List<AnimCaptureShot> Shots = new();
}

/// <summary>One camera/pose shot inside an <see cref="AnimCaptureSuitePrototype"/>.</summary>
public sealed class AnimCaptureShot
{
    public string Name = string.Empty;
    /// <summary>Name of the <c>ProceduralEditorSystem.PreviewMode</c> enum value.</summary>
    public string Mode = "Idle";
    public float Yaw;
    public float Pitch = 0.10f;
    public float Dist = 3.10f;
    public Vector3 Focus = new(0f, 1.00f, 0f);
    public float Phase = -1f;
    public float ActionT = -1f;
    /// <summary>Idle lead leg sign (+1 = Left lead, -1 = Right lead).</summary>
    public float Lead = 1f;
}
