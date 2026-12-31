using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>A mesh that isn't on the graphics card yet. One with a skeleton is in its bind pose, in metres.</summary>
public sealed record MeshData(Vertex[] Vertices, uint[] Indices, AssimpSkeletonData? Skeleton);
