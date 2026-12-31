using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Weapons;

namespace Asswipe.Client.Systems.Combat;

public sealed class CartridgeEjectionSystem : EntitySystem
{
    [Dependency] private Asswipe.Client.Managers.VulkanMeshManager _meshes = default!;
    [Dependency] private GravitySystem _gravity = default!;
    private readonly List<Debris> _items = [];
    private record struct Debris(Entity Item, Vector3 Velocity, float Age, bool Resting);

    [Event]
    public void Eject(ref CartridgeEjectedEvent ev)
    {
        var e = ev.Shooter;
        var ammo = Proto.TryIndex<AmmoPrototype>(ev.Ammo);
        if (ammo == null || !e.Has<TransformComponent>()) { DespawnEntity(ev.Item); return; }
        var body = e.Get<TransformComponent>();
        var rot = body.Rotation;
        var at = body.Position + Vector3.Transform(new Vector3(0, 1.3f, 0.35f), rot).ToDouble();
        bool mirror = false;
        if (e.Has<FirearmViewComponent>() && e.Get<FirearmViewComponent>() is var view &&
            view.GripRotation.LengthSquared() > 0.5f && FirearmSystem.DefinitionFor(e, Proto) is { } def)
        {
            mirror = FirearmViewSystem.HasMirroredGrip(e, def);
            var grip = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
            var offset = (def.FindSocket(WeaponSocketKind.EjectionPort)?.Position ?? grip) - grip;
            rot = view.GripRotation;
            at = view.GripPosition + Vector3.Transform(mirror ? WeaponPlacementSystem.FlipX(offset) : offset, rot).ToDouble();
        }
        float d = ammo.CaseDiameter;
        var scale = new Vector3(d, ammo.CaseLength * (ev.Live ? 1.4f : 1f), d);
        AddComponent(ev.Item, new TransformComponent { Position = at, Rotation = rot, Scale = scale });
        AddComponent(ev.Item, new LoadMeshComponent { MeshPath = ev.Live ? "Assets/Models/Weapons/Round.obj" : "Assets/Models/Weapons/Case.obj" });
        AddComponent(ev.Item, new MaterialComponent { Slots = [new MaterialSlot
        {
            Type = SurfaceMaterial.Metal, ColorA = new(0.72f, 0.52f, 0.2f), ColorB = new(0.58f, 0.4f, 0.14f), ColorC = new(0.42f, 0.29f, 0.1f)
        }] });
        float jitter = (ev.Item.Id % 13) * 0.06f;
        var speed = new Vector3((mirror ? 1 : -1) * (1.3f + jitter), 1f + jitter, -jitter);
        _items.Add(new Debris(ev.Item, Vector3.Transform(speed, rot), 0f, false));
    }

    public override void Update(float deltaTime)
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var part = _items[i];
            part.Age += deltaTime;
            if (!SkeletonHierarchy.IsAlive(part.Item) || part.Age >= 20f)
            {
                _items.RemoveAt(i);
                if (SkeletonHierarchy.IsAlive(part.Item))
                {
                    if (part.Item.Has<RenderMeshComponent>()) _meshes.UnloadMesh(part.Item.Get<RenderMeshComponent>().MeshId);
                    DespawnEntity(part.Item);
                }
                continue;
            }
            if (!part.Resting)
            {
                ref var t = ref part.Item.Get<TransformComponent>();
                part.Velocity += _gravity.At(t.Position) * (TurningFrame.Gravity * deltaTime);
                float speed = part.Velocity.Length();
                var dir = speed > 0f ? part.Velocity / speed : Vector3.UnitY;
                float travel = speed * deltaTime;
                if (Core.WorldQuery.RaycastWorld(t.Position, dir, travel, out var hit))
                {
                    t.Position += (dir * hit.Distance + hit.Normal * (t.Scale.X * 0.51f)).ToDouble();
                    part.Velocity = Vector3.Reflect(part.Velocity, hit.Normal) * 0.32f;
                    // Only a supporting surface can put the case to sleep.
                    part.Resting = part.Velocity.LengthSquared() < 0.2f &&
                        Vector3.Dot(hit.Normal, _gravity.UpAt(t.Position)) > 0.65f;
                    if (part.Resting)
                    {
                        // Project the casing's current tumbled axis onto the floor plane so every casing lands at its own natural heading!
                        Vector3 currentAxis = Vector3.Transform(Vector3.UnitY, t.Rotation);
                        Vector3 flat = currentAxis - hit.Normal * Vector3.Dot(currentAxis, hit.Normal);
                        if (flat.LengthSquared() < 1e-4f)
                        {
                            float ang = (part.Item.Id * 2.39996f) % MathF.Tau;
                            Vector3 refA = Vector3.Normalize(Vector3.Cross(hit.Normal, MathF.Abs(hit.Normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                            Vector3 refB = Vector3.Cross(hit.Normal, refA);
                            flat = refA * MathF.Cos(ang) + refB * MathF.Sin(ang);
                        }
                        else flat = Vector3.Normalize(flat);
                        t.Rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, hit.Normal, flat));
                    }
                }
                else t.Position += (part.Velocity * deltaTime).ToDouble();
                if (!part.Resting)
                {
                    float spinYaw = 9f + (part.Item.Id % 7) * 2.1f;
                    t.Rotation = Quaternion.Normalize(t.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 23f * deltaTime) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, spinYaw * deltaTime));
                }
                // These unparented meshes move by ref, bypassing TransformObserverSystem.
                t.WorldMatrix = t.LocalMatrix;
            }
            _items[i] = part;
        }
    }
}
