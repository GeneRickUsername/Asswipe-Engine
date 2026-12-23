using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Holding Alt and the right mouse button treats the wound the cursor is on with what is in hand, on someone else or on
/// yourself. One press is one step. It goes before building, which uses the same buttons. Only in single player: a server
/// doesn't know anyone's wounds yet.
/// </summary>
public sealed class SurgeryInputSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private SurgerySystem _surgery = default!;
    [Dependency] private WorkingHandSystem _working = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58; // after the clicks, before building

    /// <summary>How far (m) the cursor's line is followed, how far tools stick out of a hand, and how high shoulders are.</summary>
    private const float Far = 12f, Tool = 0.2f, Shoulders = 1.3f;
    private const float ResultSeconds = 2.5f;

    /// <summary>The cursor is on something to treat, so the buttons don't build.</summary>
    public bool Busy { get; private set; }

    private bool _done;
    private string _result = "";
    private float _resultFor;
    private Entity _hint = Entity.Null;

    public override void Update(float deltaTime)
    {
        _resultFor -= deltaTime;
        bool alt = InputActions.IsDown(GameAction.Interact) && !Input.IsGameplayBlockedByUi && !Input.IsMouseCapturedByUi && !_network.IsConnected;
        bool works = alt && InputActions.IsDown(GameAction.AimDownSights);
        _done &= works;
        string? hint = null;
        Busy = _done;
        if (alt && _clicks.LocalPlayer() is var player && player != Entity.Null && EditorViewport.TryMouseRay(out var origin, out var dir) && Find(player, origin, dir) is { } aim)
        {
            Busy = true;
            float share = works && !_done ? Work(player, aim, deltaTime) : _surgery.Begun(aim);
            _done |= share >= 1f;
            string on = aim.Wound is { } wound ? $"   ({WoundWords.Of(wound, WoundWork.Of(aim.Patient)!.Rules)})" : "";
            hint = char.ToUpperInvariant(aim.Step.Name[0]) + aim.Step.Name[1..] + on + (share is > 0f and < 1f ? $"   {share * 100f:F0}%" : "");
        }
        if (_resultFor > 0f) hint = hint == null ? _result : $"{hint}   {_result}";
        ShowHint(hint);
    }

    /// <summary>What someone would do where the line from the eye points. Other people come before one's own body.</summary>
    public SurgeryAim? Find(Entity player, Vector3D<double> eye, Vector3 dir)
    {
        if (!player.Has<TransformComponent>() || HandReachSystem.Busy(player) || !ActRules.CanAct(player)) return null;
        var hand = HandsSystem.Active(player);
        if (!HandsSystem.Valid(hand)) return null;
        var held = HandsSystem.Held(hand);
        var from = player.Get<TransformComponent>().Position + new Vector3D<double>(0, Shoulders, 0);
        if (_damage.Raycast(eye, dir, Far, out var hit, player, boneFilter: Anything) && (hit.Point - from).Length <= _surgery.Rules.Reach) return At(player, held, hit);
        // An arm can't work on itself.
        return _damage.Raycast(eye, dir, Far, out hit, boneFilter: Anything) && hit.Target == player && WoundReach.HandsFor(player, hit.Bone) != ClutchHands.None ? At(player, held, hit) : null;
    }

    /// <summary>Where an arm is gone, too: a new one can go there.</summary>
    private static bool Anything(string bone) => true;

    private SurgeryAim? At(Entity player, Entity held, in CharacterRayHit hit) => _surgery.Find(player, held, hit.Target, hit.Bone, hit.Point.ToFloat(), hit.Normal);

    /// <summary>Works for a while with the active hand. Returns the share (0..1) that is done.</summary>
    public float Work(Entity player, in SurgeryAim aim, float deltaTime)
    {
        var hand = HandsSystem.Active(player);
        _working.Reach(player, hand, aim.Point.ToDouble(), Tool);
        return _surgery.Work(player, HandsSystem.Held(hand), aim, deltaTime);
    }

    [Event]
    public void OnDone(Entity<TransformComponent> actor, ref SurgeryDoneEvent ev)
    {
        if (actor.Owner != _clicks.LocalPlayer()) return;
        _result = ev.Quality switch { null => "That did harm.", < 0 => "That went badly.", 0 => "Done.", _ => "That went very well." };
        _resultFor = ResultSeconds;
    }

    /// <summary>Alt-clicking a bloody tool with a swab or a flame in hand cleans it.</summary>
    [Event]
    public void OnUse(Entity<ToolDirtComponent> target, ref ItemInteractionEvent ev)
    {
        if (!ev.Handled && target.Owner == ev.Target) ev.Handled = _surgery.CleanTool(ev.Actor, ev.Tool, ev.Target);
    }

    private void ShowHint(string? text)
    {
        if (text == null)
        {
            if (_hint.IsAlive()) Proto.DespawnWidget(_hint);
            _hint = Entity.Null;
            return;
        }
        if (!_hint.IsAlive()) _hint = Proto.SpawnWidget("BuildHint", layer: 6);
        if (_hint.IsAlive()) _hint.Get<WidgetTextComponent>().Text = text;
    }
}
