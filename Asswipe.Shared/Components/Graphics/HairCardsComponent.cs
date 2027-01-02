using System.Numerics;
using Asswipe.Shared.Prototypes.Body;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Graphics;

/// <summary>
/// Enables zero-texture procedural hair-card rendering (scalp hair, beards, manes, wolf ruffs, tail plumes)
/// on any skinned entity (<c>- type: HairCards</c>). Automatically built and skinned to the entity's live skeleton.
/// </summary>
public struct HairCardsComponent : IComponent
{
    public HairCardPreset Preset;
    public float Length;
    public float CardWidth;
    public int CardCount;
    public float Curl;
    public Vector3 RootColor;
    public Vector3 TipColor;
    public int Seed;

    /// <summary>Generated procedural hair-card mesh ID (0 = pending build by HairCardSystem or creature editor).</summary>
    [YamlIgnore] public uint HairMeshId;
    /// <summary>Hash of the entity mesh + hair settings used to detect live runtime preset/color changes.</summary>
    [YamlIgnore] public ulong BuiltSignature;

    public HairCardsComponent()
    {
        Preset = HairCardPreset.ShaggyHair;
        Length = 0.165f;
        CardWidth = 0.038f;
        CardCount = 104;
        Curl = 0.34f;
        RootColor = new Vector3(0.12f, 0.075f, 0.045f);
        TipColor = new Vector3(0.30f, 0.19f, 0.11f);
        Seed = 23;
        HairMeshId = 0;
        BuiltSignature = 0;
    }

    public readonly CreatureHair ToHair() => new()
    {
        Preset = Preset,
        Length = Length,
        CardWidth = CardWidth,
        CardCount = CardCount,
        Curl = Curl,
        RootColor = RootColor,
        TipColor = TipColor,
        Seed = Seed,
    };

    public readonly ulong Signature(uint sourceMeshId)
    {
        var h = new HashCode();
        h.Add(sourceMeshId);
        h.Add((byte)Preset);
        h.Add(MathF.Round(Length, 3));
        h.Add(MathF.Round(CardWidth, 3));
        h.Add(CardCount);
        h.Add(MathF.Round(Curl, 2));
        h.Add(Seed);
        return (ulong)(uint)h.ToHashCode() | ((ulong)sourceMeshId << 32);
    }

    public static HairCardsComponent From(CreatureHair hair, uint hairMeshId = 0, ulong sig = 0) => new()
    {
        Preset = hair.Preset,
        Length = Math.Clamp(hair.Length, 0.02f, 0.65f),
        CardWidth = Math.Clamp(hair.CardWidth, 0.012f, 0.12f),
        CardCount = Math.Clamp(hair.CardCount, 12, 220),
        Curl = Math.Clamp(hair.Curl, 0f, 1f),
        RootColor = hair.RootColor,
        TipColor = hair.TipColor,
        Seed = hair.Seed,
        HairMeshId = hairMeshId,
        BuiltSignature = sig,
    };
}
