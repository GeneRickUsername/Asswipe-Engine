using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct InstanceData
{
    public Matrix4x4 WorldMatrix;
    public uint BoneBufferOffset; // 0 for static meshes, or offset into bone palette SSBO
    private readonly float _padding0;
    private readonly float _padding1;
    private readonly float _padding2;
}
