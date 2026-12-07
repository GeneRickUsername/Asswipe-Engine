using System.Numerics;

namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Bar graph of a rolling series. Whatever owns the data (e.g. the profiler view) writes <see cref="Samples"/>;
/// WidgetRenderSystem draws one bar per sample, oldest on the left, scaled to <see cref="MaxValue"/>.
/// </summary>
public struct WidgetGraphComponent : IComponent
{
    public Vector4 BarColor;

    /// <summary>Bars above <see cref="WarnThreshold"/> use this colour.</summary>
    public Vector4 WarnColor;
    public float WarnThreshold;

    /// <summary>Fixed top of the scale. 0 = auto (largest sample, at least <see cref="TargetLine"/>).</summary>
    public float MaxValue;

    /// <summary>Horizontal reference line (e.g. 16.6 ms). 0 = none.</summary>
    public float TargetLine;
    public Vector4 TargetLineColor;

    [YamlDotNet.Serialization.YamlIgnore] public float[] Samples;
    [YamlDotNet.Serialization.YamlIgnore] public int SampleCount;

    /// <summary>
    /// Optional stacked layers drawn over <see cref="Samples"/>: layer <c>l</c>'s value for column <c>i</c> is
    /// <c>StackSamples[l * StackStride + i]</c>, stacked bottom-up in layer order and coloured <c>StackColors[l]</c>.
    /// When present, <see cref="Samples"/> is drawn behind the stack as a faint total (e.g. whole frame time), so time not
    /// covered by any layer stays visible.
    /// </summary>
    [YamlDotNet.Serialization.YamlIgnore] public float[] StackSamples;
    [YamlDotNet.Serialization.YamlIgnore] public Vector4[] StackColors;
    [YamlDotNet.Serialization.YamlIgnore] public int StackLayers;
    [YamlDotNet.Serialization.YamlIgnore] public int StackStride;

    public WidgetGraphComponent()
    {
        BarColor = new Vector4(0.3f, 0.75f, 0.4f, 1f);
        WarnColor = new Vector4(0.9f, 0.35f, 0.25f, 1f);
        WarnThreshold = float.MaxValue;
        MaxValue = 0f;
        TargetLine = 0f;
        TargetLineColor = new Vector4(1f, 1f, 1f, 0.35f);
        Samples = Array.Empty<float>();
        SampleCount = 0;
        StackSamples = Array.Empty<float>();
        StackColors = Array.Empty<Vector4>();
        StackLayers = 0;
        StackStride = 0;
    }
}
