using System.Numerics;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Belts, holsters and the scabbard: their models, and that what hangs in them is inside them on the body.</summary>
[Collection("Game")]
public sealed class WornModelTests
{
    private const string Folder = "Assets/Models/Armor/Placeholders/";

    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        foreach (var folder in new[] { "Weapons", "Entities", "Armor" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });

    private static T Get<T>(string id) where T : struct
    {
        string name = typeof(T).Name[..^"Component".Length];
        var proto = Loaded.Value.TryGetEntityPrototype(id)!;
        Assert.True(proto.Components.TryGetValue(name, out var fields), $"{id} has no {name}");
        Assert.True(Loaded.Value.TryCreateComponent(name, fields, id, out var built));
        return (T)built!;
    }

    [Theory]
    [InlineData("SwordBelt")]
    [InlineData("LeatherBelt")]
    [InlineData("GunBelt")]
    [InlineData("ToolBelt")]
    [InlineData("Bag")]
    [InlineData("RifleBandolier")]
    public void HasAModelAndItsMaterials(string id)
    {
        string path = Get<LoadMeshComponent>(id).MeshPath;
        Assert.StartsWith(Folder, path);
        int count = Get<MaterialComponent>(id).Slots!.Count;
        Assert.All(MachineModelTests.Read(path).Vertices, v => Assert.InRange((int)(v.UV1.X * count), 0, count - 1));
    }

    [Theory]
    [InlineData("SwordBelt", "Scabbard", "SwordItem", 0.7f)]
    [InlineData("GunBelt", "Holster", "M1911Item", 0.12f)]
    [InlineData("GunBelt", "Cross holster", "ColtPythonItem", 0.2f)]
    [InlineData("LeatherBelt", "Holster", "M1911Item", 0.12f)]
    public void WhatHangsThereIsInsideIt(string piece, string slotName, string item, float along)
    {
        var slot = Get<ContainerComponent>(piece).Slots.Single(s => s.Name == slotName);
        string weapon = Get<WeaponItemComponent>(item).Weapon;
        Assert.True(slot.Takes(weapon, Loaded.Value.TryIndex<CombatWeaponPrototype>(weapon)));
        var def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>(weapon)!;
        var body = Get<ArmorSocketsComponent>("PlayerCharacter").Find(Get<ArmorPieceComponent>(piece).Socket)!;

        // As WeaponPlacementSystem places it: the grip in the slot, turned as the slot is.
        var grip = def.FindSocket(WeaponSocketKind.Grip)!;
        var held = HandSockets.Stowed(def, slot.SafeRotation);
        var turn = Quaternion.Concatenate(Quaternion.Inverse(Quaternion.Normalize(grip.Rotation)), held);
        var origin = slot.Position * body.Scale - Vector3.Transform(grip.Position, turn);
        float height = def.FindSocket(WeaponSocketKind.Muzzle)?.Position.Y ?? 0f;
        var point = origin + Vector3.Transform(new Vector3(0f, height, along), turn);

        var mesh = MachineModelTests.Read(Get<LoadMeshComponent>(piece).MeshPath);
        foreach (float side in new[] { -1f, 1f })
        {
            var way = Vector3.Transform(new Vector3(side, 0f, 0f), turn);
            float nearest = float.MaxValue;
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                Vector3 a = mesh.Vertices[mesh.Indices[i]].Position * body.Scale, ab = mesh.Vertices[mesh.Indices[i + 1]].Position * body.Scale - a,
                    ac = mesh.Vertices[mesh.Indices[i + 2]].Position * body.Scale - a, p = Vector3.Cross(way, ac);
                float det = Vector3.Dot(ab, p);
                if (MathF.Abs(det) < 1e-12f) continue;
                var s = point - a;
                float u = Vector3.Dot(s, p) / det, v = Vector3.Dot(way, Vector3.Cross(s, ab)) / det, t = Vector3.Dot(ac, Vector3.Cross(s, ab)) / det;
                if (u >= 0f && v >= 0f && u + v <= 1f && t > 0f) nearest = MathF.Min(nearest, t);
            }
            Assert.InRange(nearest, 0.005f, 0.04f);
        }
    }

    [Fact]
    public void TheRifleGoesOnTheSling()
    {
        var slot = Assert.Single(Get<ContainerComponent>("RifleBandolier").Slots, s => s.Name == "Rifle");
        Assert.True(slot.Takes("M16Item", Loaded.Value.TryIndex<CombatWeaponPrototype>("M16")));
        Assert.NotNull(Get<ArmorSocketsComponent>("PlayerCharacter").Find("Back"));
        Assert.Contains(Get<HolsterComponent>("PlayerEntity").Slots, s => s.Name == "Back.Rifle");
    }
}
