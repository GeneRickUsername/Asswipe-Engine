using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Wormholes;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>A wormhole that bounced light can go through, and what lights its other side.</summary>
/// <param name="Hole">From the side of the rays.</param>
public readonly record struct MouthLight(Wormhole Hole, PlaceLight Beyond);

/// <summary>What mouths.glsl knows of the wormholes near the camera, as it lies in the graphics card's memory.</summary>
public sealed unsafe class MouthTable
{
    public const int Most = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuLamp
    {
        public Vector4 Position, Direction, Color, Params;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuMouth
    {
        public Vector4 Near, Far, NearFacing, FarFacing, Ambient, SkyUp, SkyLevel, SkyDown;
        public fixed float Lamps[WormholePass.MostLights * 16];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Head
    {
        public Vector4 Count, Lens, Behind;
        public fixed float Past[WormholeBend.Entries];
        public fixed float Through[WormholeBend.Entries];
    }

    public static int Size => sizeof(Head) + Most * sizeof(GpuMouth);

    private float[] _past = [], _through = [];
    private float _fall = float.NaN;

    /// <param name="least">The least turn that is worth another ray (radians).</param>
    public void Write(Span<byte> into, IReadOnlyList<MouthLight> mouths, in WormholeLens lens, float least)
    {
        if (_fall != lens.Fall)
        {
            _fall = lens.Fall;
            (_past, _through) = (WormholeBend.Table(WormholeBend.Past, _fall), WormholeBend.Table(WormholeBend.Through, _fall));
        }
        ref var head = ref MemoryMarshal.AsRef<Head>(into);
        int count = Math.Min(mouths.Count, Most);
        head.Count = new Vector4(count, least, 0f, 0f);
        head.Lens = new Vector4(lens.Bend, lens.Fall, lens.Radii, lens.FadeAfter);
        head.Behind = new Vector4(lens.Behind, 0f, 0f, 0f);
        for (int i = 0; i < WormholeBend.Entries; i++) (head.Past[i], head.Through[i]) = (_past[i], _through[i]);
        var places = MemoryMarshal.Cast<byte, GpuMouth>(into[sizeof(Head)..]);
        for (int i = 0; i < count; i++) places[i] = Of(mouths[i]);
    }

    private static GpuMouth Of(in MouthLight mouth)
    {
        static Vector4 Turned(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        var (hole, light) = (mouth.Hole, mouth.Beyond);
        var far = hole.Far.Center.ToFloat();
        int lamps = Math.Min(light.Lights.Count, WormholePass.MostLights);
        GpuMouth gpu = new()
        {
            Near = new Vector4(hole.Near.Center.ToFloat(), (float)hole.Radius), Far = new Vector4(far, (float)hole.Length),
            NearFacing = Turned(hole.Near.Facing), FarFacing = Turned(hole.Far.Facing), Ambient = new Vector4(light.Ambient, lamps),
            SkyUp = new Vector4(light.SkyUp, 0f), SkyLevel = new Vector4(light.SkyLevel, 0f), SkyDown = new Vector4(light.SkyDown, 0f),
        };
        for (int i = 0; i < lamps; i++)
        {
            var lamp = light.Lights[i];
            ((GpuLamp*)gpu.Lamps)[i] = new GpuLamp
            {
                Position = new Vector4(far + lamp.Place, lamp.Kind), Direction = new Vector4(lamp.Direction, lamp.Range), Color = new Vector4(lamp.Color, 1f), Params = new Vector4(lamp.Inner, lamp.Outer, 0f, 0f)
            };
        }
        return gpu;
    }
}
