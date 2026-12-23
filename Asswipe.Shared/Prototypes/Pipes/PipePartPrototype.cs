using System.Numerics;
using Asswipe.Shared.Blocks;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Pipes;

/// <summary>
/// A tiny machine in the pipe line. The pipes behind it and in front of it (the side it faces) are always two nets, on or
/// off, and it is the only way across.
/// </summary>
public enum PipeDevice : byte
{
    None,
    /// <summary>Lets the pressure even out while it is on.</summary>
    Valve,
    /// <summary>Pushes forward while it is on, even against pressure.</summary>
    Pump,
}

/// <summary>A pipe or something built into one (<c>- type: pipePart</c>): valve, pump, filter, tank, vent.</summary>
public sealed class PipePartPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string Name = string.Empty;

    /// <summary>What it is made for. Parts for different states never join, but any state can end up in any of them.</summary>
    public SubstanceState Carries = SubstanceState.Gas;

    /// <summary>Litres of room inside.</summary>
    public float Volume = 30f;

    public PipeDevice Device = PipeDevice.None;

    /// <summary>A pump, or a valve for liquid or powder: litres a second it carries (gas counted at normal pressure).</summary>
    public float Rate;
    /// <summary>A pump gives up at this pressure ahead of it (kPa).</summary>
    public float MostPressure = 1000f;
    /// <summary>A filter: a pump that carries only these. Empty: everything.</summary>
    public List<string> Only = new();

    /// <summary>A gas valve: m^2 it opens.</summary>
    public float Area = 0.03f;

    /// <summary>Share of a net (0..1) that has to be solid to block this device. Less slows it.</summary>
    public float BlockedAt = 0.6f;

    /// <summary>A vent: m^2 through which gas passes between the net and the room, on the side it faces.</summary>
    public float VentArea;

    /// <summary>A broken end lets gas out through this many m^2, and anything else at this many litres a second.</summary>
    public float LeakArea = 0.03f;
    public float LeakRate = 20f;

    /// <summary>How thick (m) the pipe and the thing built into it are drawn, and where in the cell.</summary>
    public float Width = 0.12f;
    public float BodySize = 0.12f;
    public Vector3 Offset = Vector3.Zero;
    public Vector4 Color = new(0.6f, 0.62f, 0.65f, 1f);

    /// <summary>Whether a pipe can join it on a side: a valve or pump has two ends, and a vent's face stays free.</summary>
    public bool Joins(BlockSide side, BlockSide facing) =>
        Device != PipeDevice.None ? side == facing || side == facing.Opposite() : VentArea <= 0f || side != facing;
}
