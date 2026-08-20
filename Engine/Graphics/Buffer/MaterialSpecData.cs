using System.Runtime.InteropServices;

namespace Asswipe.Engine.Graphics.Buffer;

[StructLayout(LayoutKind.Sequential)]
public struct MaterialSpecData
{
    public float SpecularR;
    public float SpecularG;
    public float SpecularB;
    public float AnisotropicFactor;
}
