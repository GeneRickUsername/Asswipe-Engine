using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>Wall faces near a rig this frame (WallAvoidAnimationSystem): world point and normal, for the pose and the hands.</summary>
public struct WallAvoidStateComponent : IComponent
{
    [YamlIgnore] public List<(Vector3D<double> Point, Vector3 Normal)>? Walls;

    public WallAvoidStateComponent() { }
}
