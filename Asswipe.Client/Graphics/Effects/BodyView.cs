using Asswipe.Shared.Data.Body;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>What the player's body does to the picture (body_view.glsl).</summary>
/// <param name="Eyes">How well each eye sees.</param>
/// <param name="BloodLost">0 (enough blood) to 1: how pale and dark it gets from having too little.</param>
/// <param name="Out">0 (awake) to 1 (knocked out).</param>
/// <param name="Pain">0 to 1.</param>
/// <param name="Beat">1 as the heart beats, and 0 in between.</param>
public readonly record struct BodyView(Senses Eyes, float BloodLost = 0f, float Out = 0f, float Pain = 0f, float Beat = 0f)
{
    public static readonly BodyView Clear = new(Senses.Whole);
}
