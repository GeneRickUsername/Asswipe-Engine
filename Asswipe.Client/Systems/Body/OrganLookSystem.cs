using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Shows the organs that can be seen in a body (<see cref="OrganLookComponent"/>), such as the eyes, with the model and
/// materials of the loose part they are. The place is empty while the organ is out. Each is placed from the same pose as
/// the skin around it, or an eye would trail behind its lids.
/// </summary>
public sealed class OrganLookSystem : EntitySystem
{
    [Dependency] private Asswipe.Client.Systems.Animation.AnimationEvaluationSystem _animation = default!;
    [Dependency] private Asswipe.Systems.Physics.RagdollSystem _ragdolls = default!;
    private static readonly QueryDescription Seen = new QueryDescription().WithAll<OrganComponent, OrganLookComponent, ParentComponent, TransformComponent>();

    private readonly List<(Entity Organ, string Part)> _changed = new();

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 101; // just after SkinningPaletteSystem poses the skin

    public override void Update(float deltaTime)
    {
        if ((Timing.CurFrame & 3u) == 0u)
        {
            _changed.Clear();
            Core.World.Query(in Seen, (Entity e, ref OrganComponent organ, ref OrganLookComponent look) =>
            {
                string part = PartOf(organ, look);
                if (part != look.Shown) _changed.Add((e, part));
            });
            foreach (var (organ, part) in _changed) Show(organ, part);
        }
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool hasCam = eye != default;
        const double EyePoseRangeSq = 8.0 * 8.0;
        Core.World.Query(in Seen, (ref OrganComponent organ, ref OrganLookComponent _, ref ParentComponent parent, ref TransformComponent at) =>
        {
            // Skip eye bone-chain matrix walks for deferred/sleeping/distant rigs (> 8 m away, eyes are < 2 px).
            if (!SkeletonHierarchy.IsAlive(organ.Owner)) return;
            if (_animation.ReusePalette(organ.Owner) || _ragdolls.IsWritebackSkipped(organ.Owner)) return;
            if (hasCam && organ.Owner.Has<TransformComponent>() && (organ.Owner.Get<TransformComponent>().Position - eye).LengthSquared > EyePoseRangeSq) return;
            if (TryPose(parent.Parent, organ.Owner, out var bone)) at.WorldMatrix = FastMatrix.Multiply(at.LocalMatrix, bone);
        });
    }

    /// <summary>Where a bone is, by the pose of the bones above it, on its rig as that is drawn.</summary>
    private static bool TryPose(Entity bone, Entity rig, out Matrix4X4<double> world)
    {
        world = Matrix4X4<double>.Identity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(bone); depth++)
        {
            if (bone == rig)
            {
                world = FastMatrix.Multiply(world, rig.Get<TransformComponent>().WorldMatrix);
                return true;
            }
            if (bone.Has<TransformComponent>()) world = FastMatrix.Multiply(world, bone.Get<TransformComponent>().LocalMatrix);
            if (!SkeletonHierarchy.TryGetParent(bone, out bone)) break;
        }
        return false;
    }

    /// <summary>The loose part that an organ looks like. Empty: it is out.</summary>
    public static string PartOf(in OrganComponent organ, in OrganLookComponent look) =>
        organ.Out ? string.Empty : string.IsNullOrEmpty(organ.Item) ? look.Own.Id : organ.Item;

    private void Show(Entity organ, string part)
    {
        ref var look = ref organ.Get<OrganLookComponent>();
        look.Shown = part;
        var mesh = Read<LoadMeshComponent>(part);
        organ.Get<TransformComponent>().Scale = mesh == null ? Vector3.Zero : new Vector3(look.Size);
        if (mesh is not { } model) return;
        AddOrSet(organ, Read<MaterialComponent>(part) ?? new MaterialComponent());
        AddOrSet(organ, model);
    }

    private T? Read<T>(string prototype) where T : struct
    {
        string name = typeof(T).Name[..^"Component".Length];
        return Proto.TryGetEntityPrototype(prototype) is { } made && made.Components.TryGetValue(name, out var fields) && Proto.TryCreateComponent(name, fields, prototype, out var built)
            ? (T)built! : null;
    }

    private void AddOrSet<T>(Entity e, T component) where T : struct, IComponent
    {
        if (e.Has<T>()) SetComponent(e, component);
        else AddComponent(e, component);
    }
}
