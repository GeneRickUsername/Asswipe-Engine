using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Sits in a chair, is knocked out and killed in it, and gets up, on the ground and without gravity.</summary>
[Scenario("chair", Small = true)]
public static class ChairScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    static IEnumerable Hold(Key key, float seconds)
    {
        Input.InjectKey(key, true);
        foreach (var _ in Wait(seconds)) yield return null;
        yield return null;
        Input.InjectKey(key, false);
        yield return null;
    }

    static Entity Chair(bool buckle)
    {
        var chair = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<ChairComponent>(), (Entity e, ref ChairComponent c) => { if (c.Buckle == buckle) chair = e; });
        return chair;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        var chair = Chair(true);
        Report.Check("load", playing && player.IsAlive() && chair != Entity.Null, sp.LastError ?? "");
        if (!player.IsAlive() || chair == Entity.Null) yield break;
        var foes = new List<Entity>();
        C.World.Query(new QueryDescription().WithAll<AiComponent, CombatMovementComponent>(), (Entity e) => { if (e != player) foes.Add(e); });
        foreach (var foe in foes) foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        foreach (var _ in Wait(10f)) yield return null;

        var chairs = Sys<ChairSystem>();
        var clicks = Sys<AltClickSystem>();
        var reactions = Sys<HitReactionSystem>();
        CombatMovementComponent Move() => player.Get<CombatMovementComponent>();
        RagdollMode Rag() => player.Get<RagdollComponent>().Mode;
        bool Sits() => player.Has<SeatedComponent>() && player.Get<SeatedComponent>().Chair == chair && Move().Mode == MovementMode.Sit;
        // Where a bone is, in the chair's space.
        Vector3 Bone(string name)
        {
            ref var t = ref chair.Get<TransformComponent>();
            var at = SkeletonHierarchy.ComputeWorldMatrix(SkeletonHierarchy.BoneMap(player)[name]).GetTranslation();
            return Vector3.Transform((at - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        }
        double Off() => (player.Get<TransformComponent>().Position - Chairs.Place(chair.Get<TransformComponent>(), chair.Get<ChairComponent>())).Length;
        bool OnSeat(float within) => Vector3.Distance(Bone("hips"), chair.Get<ChairComponent>().Seat + new Vector3(0f, 0.11f, 0f)) < within;
        string Held() => player.Has<NerveComponent>() && player.Get<NerveComponent>() is var n ? $", held: pain {n.PainLeft:0.0} s, out cold {n.UnconsciousLeft:0.0} s, forced {n.ForcedDown:0.0} s" : ", held";
        string Down() => player.Has<HitReactionComponent>() && player.Get<HitReactionComponent>() is { KnockedDown: true } r ? $", down {r.DownTime:0.0} s{(r.HeldDown ? Held() : "")}{(r.Stumbling ? ", stumbling" : "")}" : "";
        string How() => $"{Off():0.00} m off its place, hips {Bone("hips"):0.00}, chest {Bone("chest"):0.00}, {Move().Mode}, {Rag()}{Down()}";
        Vector3D<double> Seat() => Chairs.Seat(chair.Get<TransformComponent>(), chair.Get<ChairComponent>()) + new Vector3D<double>(0, 0.02, 0);
        void InFront(float far)
        {
            var t = chair.Get<TransformComponent>();
            BalanceScenarios.Place(player, (t.Position + Vector3.Transform(new Vector3(0f, 0f, far), t.Rotation).ToDouble()).ToFloat(), 0f);
        }
        IEnumerable Click() => MachineStandScenarios.ClickOn(player, Seat, chair);
        IEnumerable SitDown()
        {
            InFront(1.1f);
            foreach (var _ in Wait(0.5f)) yield return null;
            chairs.Sit(player, chair);
            foreach (var _ in Wait(1.5f)) yield return null;
        }

        // ------------------------------------------------------------------ walks up and sits down
        InFront(3.5f);
        foreach (var _ in Wait(0.6f)) yield return null;
        foreach (var _ in Click()) yield return null;
        string said = clicks.Last;
        for (float t = 0; t < 6f && !Sits(); t += LastDelta) yield return null;
        foreach (var _ in Wait(2f)) yield return null;
        Report.Check("sit", Sits() && Off() < 0.02, $"{said}; {How()}");
        string limbs = string.Join(", ", new[] { "hips", "shin.L", "shin.R", "foot.L", "foot.R", "hand.L", "hand.R", "head" }.Select(b => $"{b} {Bone(b):0.00}"));
        var (knee, foot, hand) = (Bone("shin.L"), Bone("foot.L"), Bone("hand.L"));
        Report.Check("pose", OnSeat(0.06f) && knee.Z > 0.25f && MathF.Abs(knee.Y - Bone("hips").Y) < 0.15f && foot.Y is > 0f and < 0.22f && foot.Z > 0.2f
            && hand.Y > knee.Y && hand.Y < knee.Y + 0.25f && hand.Z > 0.05f, limbs);

        foreach (var key in new[] { Key.W, Key.A, Key.S, Key.D })
            foreach (var _ in Hold(key, 0.3f)) yield return null;
        Report.Check("keys", Sits() && Off() < 0.02, How());
        Report.Check("taken", foes.Count > 0 && chairs.Refusal(foes[0], chair) == "taken", foes.Count > 0 ? chairs.Refusal(foes[0], chair) ?? "" : "no one else");

        // ------------------------------------------------------------------ the chair moves, and leans
        var stood = chair.Get<TransformComponent>();
        void MoveChair(Vector3 by, float lean)
        {
            ref var t = ref chair.Get<TransformComponent>();
            t.Position = stood.Position + by.ToDouble();
            t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, lean) * stood.Rotation);
            t.WorldMatrix = t.LocalMatrix;
        }
        double worst = 0;
        for (float t = 0; t < 1f; t += LastDelta)
        {
            MoveChair(new Vector3(0f, t, t * 2f), t * 0.6f);
            yield return null;
            worst = Math.Max(worst, Off());
        }
        foreach (var _ in Wait(0.3f)) yield return null;
        Report.Check("carried", Sits() && worst < 0.1 && Off() < 0.02 && OnSeat(0.06f), $"at worst {worst:0.000} m; {How()}");
        MoveChair(Vector3.Zero, 0f);
        foreach (var _ in Wait(0.5f)) yield return null;

        // ------------------------------------------------------------------ a blow that sends anyone else flying
        void Hit(HitFlags flags)
        {
            var at = SkeletonHierarchy.ComputeWorldMatrix(SkeletonHierarchy.BoneMap(player)["chest"]).GetTranslation();
            reactions.React(new CharacterHitEvent(player, "chest", at, Vector3.Normalize(new Vector3(1f, 0.4f, 0.6f)), 900f, 0f, flags));
        }
        // Such a blow can put it out cold for minutes: it is healed, to see what happens when it comes round.
        void Heal() { Sys<BodySystem>().Restore(player); Sys<NerveSystem>().Restore(player); }
        Hit(HitFlags.Launch);
        bool limp = false;
        float slid = 0f, swung = 0f;
        var chest = Bone("chest");
        for (float t = 0; t < 1f; t += LastDelta)
        {
            yield return null;
            limp |= Rag() == RagdollMode.Active && player.Get<RagdollComponent>().PhysicsWeight >= 1f;
            slid = MathF.Max(slid, Vector3.Distance(Bone("hips"), chair.Get<ChairComponent>().Seat + new Vector3(0f, 0.11f, 0f)));
            swung = MathF.Max(swung, Vector3.Distance(Bone("chest"), chest));
        }
        Report.Check("hit", limp && slid < 0.15f && swung is > 0.05f and < 1f && Sits(), $"limp {limp}, hips {slid:0.00} m off the seat, the chest swung {swung:0.00} m; {How()}");
        float took = 1f;
        for (; took < 12f && Rag() != RagdollMode.Animated; took += LastDelta) { Heal(); yield return null; }
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("hit.over", Rag() == RagdollMode.Animated && Sits() && Off() < 0.02 && OnSeat(0.06f), $"after {took:0.0} s; {How()}");

        foreach (var _ in Hold(Key.Q, 0f)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        bool slumped = Rag() == RagdollMode.Active && Sits() && OnSeat(0.15f);
        string how = How();
        foreach (var _ in Hold(Key.Q, 0f)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("limp", slumped && Rag() == RagdollMode.Animated && Sits() && OnSeat(0.06f), $"{how}; then {How()}");

        // ------------------------------------------------------------------ getting up
        bool Up() => !player.Has<SeatedComponent>() && !player.Has<HeldInPlaceComponent>() && Move().Mode is MovementMode.Free or MovementMode.Lane && Move().Grounded;
        foreach (var _ in Hold(Key.Space, 0.05f)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("jump", Up() && Off() is > 0.4 and < 1.2, How());
        foreach (var _ in SitDown()) yield return null;
        bool sat = Sits();
        foreach (var _ in Click()) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("click-up", sat && Up() && Off() is > 0.4 and < 1.2, $"sat {sat}; {clicks.Last}; {How()}");

        // ------------------------------------------------------------------ one without a belt lets go
        var buckled = chair;
        chair = Chair(false);
        foreach (var _ in SitDown()) yield return null;
        sat = Sits();
        Hit(HitFlags.Launch);
        double thrown = 0;
        for (float t = 0; t < 1.5f; t += LastDelta) { yield return null; thrown = Math.Max(thrown, Vector3.Distance(Bone("hips"), chair.Get<ChairComponent>().Seat)); }
        bool loose = !player.Has<SeatedComponent>() && !player.Has<HeldInPlaceComponent>();
        how = How();
        for (float t = 0; t < 20f && (Rag() != RagdollMode.Animated || Move().GettingUp); t += LastDelta) { Heal(); yield return null; }
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("no-buckle", sat && loose && thrown > 0.6 && Up(), $"sat {sat}, thrown {thrown:0.00} m; {how}; then {How()}");
        chair = buckled;

        // ------------------------------------------------------------------ killed in it
        foreach (var _ in SitDown()) yield return null;
        Hit(HitFlags.Lethal | HitFlags.Launch);
        foreach (var _ in Wait(3f)) yield return null;
        Report.Check("dead", player.Get<HitReactionComponent>().Dead && Rag() == RagdollMode.Limp && OnSeat(0.15f), How());
        for (float t = 0; t < 1f; t += LastDelta) { MoveChair(new Vector3(0f, 0f, t * 2f), 0f); yield return null; }
        bool followed = OnSeat(0.15f);
        how = How();
        var far = chair.Get<TransformComponent>().Position + new Vector3D<double>(6, 1, 0);
        Sys<SpaceSystem>().Cross(chair, far, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f));
        yield return null; yield return null;
        bool jumped = OnSeat(0.2f) && Vector3.Distance(Bone("chest"), Bone("hips")) < 0.6f;
        Report.Check("dead.carried", followed && jumped, $"{how}; through a wormhole: {How()}");
        sp.Leave();

        // ------------------------------------------------------------------ without gravity
        foreach (var _ in Wait(0.5f)) yield return null;
        playing = sp.Play("Hold");
        foreach (var _ in Wait(1f)) yield return null;
        player = sp.PlayerEntity;
        chair = Chair(false);
        if (!playing || !player.IsAlive() || chair == Entity.Null) { Report.Check("floating", false, sp.LastError ?? "no chair"); yield break; }
        ref var there = ref player.Get<TransformComponent>();
        there.Position = chair.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(0f, 0.2f, 1f), chair.Get<TransformComponent>().Rotation).ToDouble();
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        yield return null;
        foreach (var _ in Click()) yield return null;
        foreach (var _ in Wait(2f)) yield return null;
        bool sits = Sits() && Off() < 0.02 && OnSeat(0.06f);
        how = $"{clicks.Last}; {How()}";
        foreach (var _ in Hold(Key.Space, 0.05f)) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("floating", sits && !player.Has<SeatedComponent>() && Move().Mode != MovementMode.Sit && Off() is > 0.3 and < 3, $"{how}; then {How()}");
        sp.Leave();
    }
}
