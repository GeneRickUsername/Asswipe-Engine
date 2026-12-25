using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>
/// Keeps palms on what they hold when the wrist can't turn as far as the hold wants. The arm's solver then leaves the palm beside
/// it, because the palm is a hand's length from the wrist; this sees by how much, and has the arm go that much further.
/// </summary>
public sealed class HandSettleSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 41; // after the hands have solved

    /// <summary>The share of what is missing that is made up for each second, and the most an arm goes past its target (m).</summary>
    private const float Speed = 12f, Most = 0.12f;

    private static readonly QueryDescription Settling = new QueryDescription().WithAll<HandSettleComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>What to add to a hand's target for its <paramref name="socket"/> to get to <paramref name="wanted"/>.</summary>
    public Vector3D<double> Aim(Entity e, bool left, string bone, string socket, in Vector3D<double> wanted)
    {
        if (!e.Has<HandSettleComponent>()) AddComponent(e, new HandSettleComponent());
        ref var settle = ref e.Get<HandSettleComponent>();
        ref var hold = ref left ? ref settle.Left : ref settle.Right;
        if (!hold.Kept) hold.Add = Vector3.Zero;
        hold.Kept = true;
        (hold.Bone, hold.Socket, hold.Wanted) = (bone, socket, wanted);
        return hold.Add.ToDouble();
    }

    public void Release(Entity e)
    {
        if (e.Has<HandSettleComponent>()) RemoveComponent<HandSettleComponent>(e);
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Settling, (Entity e) => _scratch.Add(e));
        float share = 1f - MathF.Exp(-Speed * deltaTime);
        foreach (var e in _scratch)
        {
            ref var settle = ref e.Get<HandSettleComponent>();
            Follow(e, ref settle.Right, share);
            Follow(e, ref settle.Left, share);
        }
    }

    private static void Follow(Entity e, ref HandSettleComponent.Hold hold, float share)
    {
        bool asked = hold.Bone != null;
        hold.Kept = asked;
        if (!asked || !HandSockets.TryWorld(e, hold.Bone!, hold.Socket ?? string.Empty, out var at, out _)) return;
        hold.Add += (hold.Wanted - at).ToFloat() * share;
        if (hold.Add.Length() is > Most and var far) hold.Add *= Most / far;
        hold.Bone = null; // until it is asked for again
    }
}
