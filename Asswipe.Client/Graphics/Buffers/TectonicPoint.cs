using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct TectonicPoint
{
    public Vector3 Position;
    public float _pad0;      // Dummy pad to force velocity to byte 16
    public Vector3 Velocity;
    public float BaseHeight;
};

[StructLayout(LayoutKind.Sequential)]
public struct PlateCell
{
    public Vector3 Position;
    public float _pad0;      // Dummy pad to force velocity to byte 16
    public Vector3 Velocity;
    public float BaseHeight;
    public int PlateId;
    public float BoundaryDist;
    public Vector2 _pad1;       // Dummy pad to round total struct size up to 48 bytes
};
