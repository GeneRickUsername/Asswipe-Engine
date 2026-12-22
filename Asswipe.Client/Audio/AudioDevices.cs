using Silk.NET.OpenAL;
using Silk.NET.OpenAL.Extensions.Creative;
using Silk.NET.OpenAL.Extensions.EXT;
using Silk.NET.OpenAL.Extensions.EXT.Enumeration;

namespace Asswipe.Client.Audio;

/// <summary>The names of the speakers and microphones plugged in right now.</summary>
public static unsafe class AudioDevices
{
    public static IReadOnlyList<string> Outputs()
    {
        using var contexts = ALContext.GetApi(true);
        return contexts.TryGetExtension<EnumerateAll>(null, out var names)
            ? names.GetStringList(GetEnumerateAllContextStringList.AllDevicesSpecifier).ToList() : [];
    }

    public static IReadOnlyList<string> Microphones()
    {
        using var contexts = ALContext.GetApi(true);
        return contexts.TryGetExtension<CaptureEnumerationEnumeration>(null, out var names)
            ? names.GetStringList(GetCaptureContextStringList.CaptureDeviceSpecifiers).ToList() : [];
    }
}
