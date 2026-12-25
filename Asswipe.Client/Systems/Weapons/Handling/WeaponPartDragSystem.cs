using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>
/// With a gun up to the eyes (<see cref="CloseLookComponent"/>), the mouse takes hold of its parts and drags them: the slide or charging
/// handle, the hammer, the selector, the magazine or the cylinder. The gun's springs and links do the rest. It can hold the gun
/// at its support too, and a hand that still holds something when the gun goes down stays there. A click on
/// the magazine well uses what the other hand holds there (<see cref="WeaponSocketClickedEvent"/>).
/// </summary>
public sealed class WeaponPartDragSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private WeaponRigSystem _rigs = default!;
    [Dependency] private HeldWeaponViewSystem _held = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -67; // before FirearmSystem moves the parts

    /// <summary>How far up the weapon has to be (0 to 1) for its parts to be taken.</summary>
    private const float Up = 0.9f;

    private readonly List<WeaponPartHandles.Handle> _handles = new();
    private WeaponPartHandles.Handle _handle;
    private float _from, _grabbed;
    private Entity _dragger = Entity.Null;

    private static readonly QueryDescription Holders = new QueryDescription().WithAll<HeldPartComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        if (_dragger != Entity.Null)
        {
            Drag(deltaTime);
            return;
        }
        _scratch.Clear();
        Core.World.Query(in Holders, (Entity e, ref HeldPartComponent held) => { if (held.Stays) _scratch.Add(e); });
        foreach (var e in _scratch) Stay(e, deltaTime);
        if (!InputActions.IsPressed(GameAction.Attack) || Input.IsMouseCapturedByUi) return;
        var player = _clicks.LocalPlayer();
        if (!TryGun(player, out var gun, out var def, out var origin, out var turn) || player.Get<FirearmComponent>().Busy) return;
        float reach = gun.Get<CloseLookComponent>().SocketRadius;
        bool part = NearestPart(player, gun, def, origin, turn, ref reach);
        if (NearestWell(player, gun, def, origin, turn, ref reach) is { } well)
        {
            var other = InOtherHand(player, gun);
            if (other == Entity.Null) return;
            var ev = new WeaponSocketClickedEvent(player, gun, well);
            EventBus.Raise(other, ref ev);
        }
        else if (part)
        {
            Still(player, def, ref origin, ref turn);
            if (WeaponPartHandles.Along(_handle, origin, turn, out _grabbed)) Take(player);
        }
    }

    private void Take(Entity player)
    {
        _from = _handle.Part >= 0 ? player.Get<FirearmComponent>().Mechanism!.X[_handle.Part] : 0f;
        _dragger = player;
        AddComponent(player, new HeldPartComponent { Part = _handle.Part, At = _from, Where = _handle.At, Way = Vector3.Normalize(_handle.Move) });
    }

    private void Drag(float dt)
    {
        var player = _dragger;
        bool ours = TryGun(player, out var gun, out var def, out var origin, out var turn);
        if (!SkeletonHierarchy.IsAlive(player) || !player.Has<HeldPartComponent>())
        {
            _dragger = Entity.Null;
            return;
        }
        ref var held = ref player.Get<HeldPartComponent>();
        held.Seconds += dt;
        if (ours && InputActions.IsDown(GameAction.Attack))
        {
            Still(player, def, ref origin, ref turn);
            if (!WeaponPartHandles.Along(_handle, origin, turn, out float now)) return;
            float to = _from + now - _grabbed;
            held.At = held.Part >= 0 ? Math.Clamp(to, 0f, def.Mechanism!.Parts[held.Part].Travel) : 0f;
            held.Over = to - held.At;
            return;
        }
        _dragger = Entity.Null;
        if (!ours && InputActions.IsDown(GameAction.Attack) && CanStay(player))
        {
            // The gun goes down with the hand still on it.
            (held.Stays, held.Over) = (true, 0f);
            return;
        }
        LetGo(player);
    }

    /// <summary>A hand that was left on the gun: it lets go when the gun comes up to the eyes again, or when it or the gun is needed.</summary>
    private void Stay(Entity player, float dt)
    {
        ref var held = ref player.Get<HeldPartComponent>();
        held.Seconds += dt;
        held.ButtonUp |= !InputActions.IsDown(GameAction.Attack);
        if (CloseLookView.Active(player) || !CanStay(player)) LetGo(player);
    }

    private static bool CanStay(Entity player)
    {
        if (!player.Has<HeldFirearmComponent>() || !player.Has<FirearmComponent>() || player.Get<FirearmComponent>() is not { Drawn: true, Busy: false } || HandReachSystem.Busy(player)) return false;
        // The hand is full of something else, except of the magazine that it is putting in.
        return player.Has<MagazineHandlingComponent>() || InOtherHand(player, player.Get<HeldFirearmComponent>().Item) == Entity.Null;
    }

    private void LetGo(Entity player)
    {
        var let = player.Get<HeldPartComponent>();
        RemoveComponent<HeldPartComponent>(player);
        if (!player.Has<FirearmComponent>() || !player.Has<HeldFirearmComponent>()) return;
        var gun = player.Get<HeldFirearmComponent>().Item;
        if (!SkeletonHierarchy.IsAlive(gun)) return;
        var ev = new WeaponPartReleasedEvent(player, gun, let.Part, let.At);
        EventBus.Raise(gun, ref ev);
    }

    /// <summary>
    /// The gun's place without the pull on it (<see cref="WeaponTugComponent"/>). The mouse is measured against that: if the gun gave way under
    /// its own measure, it would shake.
    /// </summary>
    private static void Still(Entity player, WeaponDefinitionPrototype def, ref Vector3D<double> origin, ref Quaternion turn)
    {
        if (!player.Has<FirearmViewComponent>() || player.Get<FirearmViewComponent>() is not { Close: > 0f } view) return;
        var grip = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        if (NaturalWeaponsComponent.WieldsLeft(player)) grip = HeldWeaponViewSystem.FlipX(grip);
        turn = view.StillRotation;
        origin = view.StillPosition - Vector3.Transform(grip, turn).ToDouble();
    }

    /// <summary>The gun that is up to the eyes, and where it was last drawn.</summary>
    public bool TryGun(Entity player, out Entity gun, out WeaponDefinitionPrototype def, out Vector3D<double> origin, out Quaternion turn)
    {
        (gun, def, origin, turn) = (Entity.Null, null!, default, Quaternion.Identity);
        if (!SkeletonHierarchy.IsAlive(player) || !CloseLookView.Active(player) || !player.Has<HeldFirearmComponent>() || !player.Has<FirearmComponent>() ||
            player.Get<FirearmComponent>().Mechanism == null) return false;
        var looking = player.Get<LookingCloselyComponent>();
        gun = looking.Item;
        if (looking.Raised < Up || !SkeletonHierarchy.IsAlive(gun) || player.Get<HeldFirearmComponent>().Item != gun ||
            Proto.TryIndex<WeaponDefinitionPrototype>(gun.Get<WeaponItemComponent>().Weapon) is not { Mechanism: not null } found) return false;
        def = found;
        foreach (var placed in _held.Placed(player))
        {
            if (placed.Where != HeldWeaponViewSystem.Where.InHand || placed.Weapon != def.ID) continue;
            (origin, turn) = (placed.Position, placed.Rotation);
            return true;
        }
        return false;
    }

    public static Entity InOtherHand(Entity player, Entity gun) =>
        HandsSystem.All(player).Select(HandsSystem.Held).FirstOrDefault(i => i != Entity.Null && i != gun, Entity.Null);

    /// <summary>The parts that hands work, where they are now in the gun's frame.</summary>
    public IReadOnlyList<WeaponPartHandles.Handle> Parts(Entity player, Entity gun, WeaponDefinitionPrototype def)
    {
        _handles.Clear();
        if (def.Mechanism is not { } m || _rigs.ModelOf(def) is not { } model || player.Get<FirearmComponent>() is not { Mechanism: { } state } f) return _handles;
        WeaponPartHandles.Collect(model, m, state.X, _handles);
        bool magazine = f.MagazineInserted || m.HasCylinder || InOtherHand(player, gun) is var other && other != Entity.Null && other.Has<MagazineItemComponent>() && other.Get<MagazineItemComponent>().Weapon == def.ID;
        _handles.RemoveAll(h => !MechanismHandling.CanTake(f, m, h.Part) || h.Part == m.IndexOf(m.Magazine) && !magazine);
        // An empty hand can hold the gun where it is supported.
        if (InOtherHand(player, gun) == Entity.Null && def.FindSocket(WeaponSocketKind.SupportHand) is { } support)
            _handles.Add(new WeaponPartHandles.Handle(HeldPartComponent.Support, support.Position, Vector3.UnitZ));
        return _handles;
    }

    private bool NearestPart(Entity player, Entity gun, WeaponDefinitionPrototype def, Vector3D<double> origin, Quaternion turn, ref float reach)
    {
        bool found = false;
        foreach (var handle in Parts(player, gun, def))
            if (Closer(origin + Vector3.Transform(handle.At, turn).ToDouble(), ref reach)) (found, _handle) = (true, handle);
        return found;
    }

    private WeaponSocketDefinition? NearestWell(Entity player, Entity gun, WeaponDefinitionPrototype def, Vector3D<double> origin, Quaternion turn, ref float reach) =>
        InOtherHand(player, gun) != Entity.Null && def.FindSocket(WeaponSocketKind.Magazine) is { } well &&
        Closer(origin + Vector3.Transform(well.Position, turn).ToDouble(), ref reach) ? well : null;

    /// <summary>Whether the cursor's line passes a point closer than <paramref name="reach"/>, which then becomes that near.</summary>
    private static bool Closer(Vector3D<double> at, ref float reach)
    {
        if (!EditorViewport.TryMouseRay(out var eye, out var ray)) return false;
        float off = Vector3.Cross(Vector3.Normalize(ray), (at - eye).ToFloat()).Length();
        if (off >= reach) return false;
        reach = off;
        return true;
    }
}
