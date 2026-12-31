using System.Numerics;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Maps;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>
/// How sound is traced and heard (<c>- type: acoustics</c>, id <see cref="DefaultId"/>). The defaults here are the fallback
/// when the file is missing.
/// </summary>
public sealed class AcousticsPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    // ---- the CPU
    /// <summary>Threads sound rays may use at once, the main one included. 1: only the main one. 0: half of what the CPU has, 4 at most.</summary>
    public int RayThreads = 0;
    /// <summary>Fewer fan rays than this in a frame aren't worth waking other threads for.</summary>
    public int MinSharedFanRays = 32;

    // ---- the rays bouncing around the listener
    /// <summary>Directions looked in; a full turn of them takes FanRays / RaysPerFrame frames.</summary>
    public int FanRays = 128;
    public int RaysPerFrame = 16;
    public int MaxBounces = 4;
    public float MaxRayLength = 150f;
    /// <summary>Metres the listener may move in a frame before everything it knows is traced afresh (a respawn).</summary>
    public float TeleportDistance = 4f;

    // ---- per sound
    public int SolvesPerFrame = 6;
    /// <summary>Seconds before a sound is traced again. Which side it is on still follows the camera every frame.</summary>
    public float SolveInterval = 0.1f;
    /// <summary>Fan rays each sound is tested against per solve, and for its first one (which has nothing to average with).</summary>
    public int SourceRays = 16;
    public int FirstSourceRays = 32;
    /// <summary>Mirror surfaces tried for one-bounce echoes, and how many of the largest are paired up for two-bounce ones.</summary>
    public int MirrorPlanes = 12;
    public int SecondOrderPlanes = 5;
    /// <summary>Loudest echoes kept per sound.</summary>
    public int MaxEchoes = 8;
    /// <summary>Echoes quieter than this are dropped.</summary>
    public float MinEchoGain = 0.002f;
    /// <summary>Metres around a sound where geometry can't block it (feet on a floor, a hit on a wall).</summary>
    public float SourceMargin = 0.2f;
    /// <summary>How far round an obstacle (m) sound is tried when the straight line is blocked.</summary>
    public List<float> BendRadii = new() { 0.6f, 1.8f };
    /// <summary>Seconds over which the scattered sound and the reverb average.</summary>
    public float SmoothTime = 0.25f;

    // ---- air
    public float SpeedOfSound = 343f;
    /// <summary>dB lost per metre [low, mid, high].</summary>
    public Vector3 AirLoss = new(0.001f, 0.005f, 0.05f);

    // ---- water
    public float WaterSpeed = 1480f;
    /// <summary>dB [low, mid, high] a sound loses going through the surface, either way.</summary>
    public Vector3 SurfaceLoss = new(14f, 26f, 45f);
    /// <summary>dB [low, mid, high] an ear full of water loses of everything.</summary>
    public Vector3 WaterHearing = new(0f, 3f, 10f);
    /// <summary>How many times as far sounds in the water are heard in it.</summary>
    public float WaterCarry = 3f;
    /// <summary>How much of its side a sound keeps for someone under water, where it gets to both ears at almost the same time.</summary>
    public float WaterSides = 0.2f;
    /// <summary>Metres over and under the surface within which one is partly in it.</summary>
    public float SurfaceEdge = 0.08f;

    // ---- reverb
    public float ReverbGain = 0.7f;
    /// <summary>The most reverb a sound may make, against its loudness at its reference distance.</summary>
    public float MaxReverb = 0.6f;
    public float MaxReverbTime = 7f;

    // ---- the listener's head
    /// <summary>Seconds between the ears for a sound from the side.</summary>
    public float EarDelay = 0.00065f;
    /// <summary>How far to one side a sound can go, 0..1.</summary>
    public float PanWidth = 0.85f;
    /// <summary>Share of the [low, mid, high] the head takes from the ear facing away.</summary>
    public Vector3 HeadShadow = new(0f, 0.2f, 0.55f);
    /// <summary>Share of the highs lost from straight behind.</summary>
    public float BehindShadow = 0.25f;

    // ---- output
    public int MaxVoices = 32;
    public float MasterVolume = 0.8f;

    // ---- what surfaces are made of, when they have no AcousticSurface
    public ProtoId<AcousticMaterialPrototype> DefaultSurface = "Soil";
    public Dictionary<BrushTag, ProtoId<AcousticMaterialPrototype>> BrushSurfaces = new();
    public Dictionary<SurfaceMaterial, ProtoId<AcousticMaterialPrototype>> MaterialSurfaces = new();
    /// <summary>What the bare ground of a planet is underfoot and under wheels. To echoes it is all <see cref="DefaultSurface"/>.</summary>
    public Dictionary<GroundLayer, ProtoId<AcousticMaterialPrototype>> GroundSurfaces = new();
}
