using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Dependency = Asswipe.Engine.DependencyAttribute;

namespace Asswipe.Client.Managers;

public record MaterialKey(string AlbedoPath, string NormalPath);

