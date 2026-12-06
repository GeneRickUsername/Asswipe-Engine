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
    }
}
