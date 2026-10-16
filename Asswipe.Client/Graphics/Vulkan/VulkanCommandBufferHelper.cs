using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanCommandBufferHelper
{
    private readonly Vk _vk;
    private readonly Device _device;

    public VulkanCommandBufferHelper(Vk vk, Device device)
    {
        _vk = vk;
        _device = device;
    }

    /// <summary>
    /// Begins recording a primary command buffer for one-time submission.
    /// </summary>
    public CommandBuffer BeginSingleTimeCommands(CommandPool pool)
    {
        CommandBufferAllocateInfo allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            Level = CommandBufferLevel.Primary,
            CommandPool = pool,
            CommandBufferCount = 1
        };

        _vk.AllocateCommandBuffers(_device, &allocInfo, out CommandBuffer commandBuffer);

        CommandBufferBeginInfo beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };

        _vk.BeginCommandBuffer(commandBuffer, &beginInfo);
        return commandBuffer;
    }

    /// <summary>
    /// Ends recording and submits the command buffer directly to the queue, blocking until execution finishes.
    /// Used for transient operations like buffer copying or image layout transitions.
    /// </summary>
    public void EndSingleTimeCommands(CommandBuffer commandBuffer, CommandPool pool, Queue queue)
    {
        _vk.EndCommandBuffer(commandBuffer);

        SubmitInfo submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer
        };

        _vk.QueueSubmit(queue, 1, &submitInfo, default);
        _vk.QueueWaitIdle(queue);

        _vk.FreeCommandBuffers(_device, pool, 1, &commandBuffer);
    }
}
