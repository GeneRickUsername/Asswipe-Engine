using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Definitions.Animation;

namespace Asswipe.Shared.Events.Animation;

public record struct PoseEvaluationEvent(Entity RootEntity, float DeltaTime, AnimationPoseGraphAsset Graph, Dictionary<string, BonePoseSample> WorkingBones);

