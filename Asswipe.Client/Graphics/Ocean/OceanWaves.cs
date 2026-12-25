using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>The waves of one sea at a time, added up on the graphics card (ocean_fft.comp) into pictures that repeat over the water: one layer for each
/// cascade of its <see cref="WaveSpectrum"/>.</summary>
public sealed unsafe class OceanWaves : IDisposable
{
    private const string Shader = "Assets/Shaders/ocean_fft.comp";
    private readonly record struct Push(float Time, uint Columns);

    private readonly ComputeProgram _program;
    private readonly VulkanBuffer _waves, _between;

    public WaveSpectrum Spectrum { get; }
    /// <summary>How far each point goes along the first axis, up and along the second one (m).</summary>
    public LayeredImage Shift { get; }
    /// <summary>How the height changes along both axes, and then how the shift along each axis changes along it.</summary>
    public LayeredImage Slope { get; }
    /// <summary>The time they are from (s).</summary>
    public double Time { get; private set; }
    /// <summary>How often the waves were worked out.</summary>
    public int Made { get; private set; }

    public OceanWaves(VulkanContext vulkan, VulkanBufferManager buffers, WaveSpectrum spectrum)
    {
        Spectrum = spectrum;
        const int count = WaveSpectrum.Cascades * WaveSpectrum.Size * WaveSpectrum.Size;
        ulong bytes = (ulong)(count * 2 * sizeof(Vector4));
        _waves = buffers.CreateBuffer(bytes, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        _between = buffers.CreateBuffer(bytes, BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.DeviceLocalBit);
        using (var staging = buffers.CreateBuffer(bytes, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
        {
            var mapped = staging.GetMappedSpan<Vector4>();
            for (int i = 0; i < count; i++) (mapped[i * 2], mapped[i * 2 + 1]) = (spectrum.Amplitudes[i], new Vector4(spectrum.Waves[i], 0f));
            var cmd = buffers.BeginSingleTimeCommands();
            BufferCopy copy = new(0, 0, bytes);
            vulkan.Vk.CmdCopyBuffer(cmd, staging.Handle, _waves.Handle, 1, &copy);
            buffers.EndSingleTimeCommands(cmd);
        }

        LayeredImage Picture() => new(vulkan, WaveSpectrum.Size, WaveSpectrum.Cascades, (uint)BitOperations.Log2(WaveSpectrum.Size) + 1, Format.R16G16B16A16Sfloat,
            ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit);
        (Shift, Slope) = (Picture(), Picture());
        _program = new ComputeProgram(vulkan, 1, (uint)sizeof(Push), DescriptorType.StorageBuffer, DescriptorType.StorageBuffer, DescriptorType.StorageImage, DescriptorType.StorageImage);
        _program.Bind(0, _waves.Handle);
        _program.Bind(1, _between.Handle);
        _program.Bind(2, Shift.Finest, default, ImageLayout.General);
        _program.Bind(3, Slope.Finest, default, ImageLayout.General);
    }

    /// <summary>Works out the waves at a time (s), outside any rendering pass.</summary>
    public void Record(CommandBuffer cmd, double time)
    {
        Ready(cmd);
        float at = (float)(time % WaveSpectrum.Period);
        _program.Run(cmd, 0, Shader, new Push(at, 0), WaveSpectrum.Size, WaveSpectrum.Cascades);
        _program.Run(cmd, 0, Shader, new Push(at, 1), WaveSpectrum.Size, WaveSpectrum.Cascades);
        Shift.Shrink(cmd);
        Slope.Shrink(cmd);
        (Time, Made) = (time, Made + 1);
    }

    /// <summary>Gets pictures that were never filled ready to be bound, for when the sea is only seen from afar.</summary>
    public void Rest(CommandBuffer cmd)
    {
        Ready(cmd);
        Shift.Shrink(cmd);
        Slope.Shrink(cmd);
    }

    private void Ready(CommandBuffer cmd)
    {
        Shift.Move(cmd, ImageLayout.Undefined, ImageLayout.General, 0, 1);
        Slope.Move(cmd, ImageLayout.Undefined, ImageLayout.General, 0, 1);
    }

    public void Dispose()
    {
        _program.Dispose();
        _waves.Dispose();
        _between.Dispose();
        Shift.Dispose();
        Slope.Dispose();
    }
}
