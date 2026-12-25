using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.UI;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Models;
using Asswipe.Shared.Prototypes.Body;
using Silk.NET.Assimp;
using File = System.IO.File;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Makes isometric icons of entity prototypes from their models (<see cref="IsometricIcon"/>): a picture is drawn the
/// first time it is asked for, a couple a frame, and kept in atlas pages.
/// </summary>
public sealed unsafe class EntityIconSystem : EntitySystem
{
    [Dependency] private UiRenderer _renderer = default!;

    private const int Size = 64, PerRow = 8, PerPage = PerRow * PerRow, PerFrame = 2;
    private const string Cube = "Assets/Models/cube.obj";
    private static readonly Vector3 Plain = new(0.3f);

    private sealed record Model(Vector3[] Positions, int[] Indices, float[] Slots);

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    private readonly Assimp _assimp = Assimp.GetApi();
    private readonly Dictionary<string, Model?> _models = new();
    private readonly Dictionary<string, (UiTexture Page, Vector2 Uv0, Vector2 Uv1)?> _icons = new();
    private readonly Queue<string> _wanted = new();
    private readonly List<UiTexture> _pages = new();
    private int _used;

    public override void RegisterSystem() { }

    /// <summary>The icon of a prototype, if it has been drawn. Asking for one that hasn't queues it.</summary>
    public bool TryGet(string prototype, out UiTexture page, out Vector2 uv0, out Vector2 uv1)
    {
        page = null!;
        uv0 = uv1 = default;
        if (!_icons.TryGetValue(prototype, out var icon))
        {
            _icons[prototype] = null;
            _wanted.Enqueue(prototype);
            return false;
        }
        if (icon is not { } found) return false;
        (page, uv0, uv1) = found;
        return true;
    }

    public override void Update(float deltaTime)
    {
        for (int i = 0; i < PerFrame && _wanted.Count > 0; i++)
        {
            string id = _wanted.Dequeue();
            try { Draw(id); }
            catch (Exception ex) { LogWarning($"No icon for '{id}': {ex.Message}"); }
        }
    }

    private void Draw(string id)
    {
        var triangles = Triangles(id);
        if (triangles.Count == 0) return; // nothing to show: the entry stays empty
        var pixels = IsometricIcon.Render(triangles, Size, encodeSrgb: !_renderer.LinearizesColors);

        if (_used % PerPage == 0) _pages.Add(_renderer.TextureManager.Create(Size * PerRow, Size * PerRow));
        var page = _pages[^1];
        int cell = _used++ % PerPage, x = cell % PerRow * Size, y = cell / PerRow * Size;
        page.SetData(x, y, Size, Size, pixels);
        var uv = new Vector2(x, y) / (Size * PerRow);
        _icons[id] = (page, uv, uv + new Vector2(1f / PerRow));
    }

    /// <summary>The prototype's model as it spawns: its own mesh, and a machine's controls and indicators on it.</summary>
    private List<IconTriangle> Triangles(string id)
    {
        var triangles = new List<IconTriangle>();
        if (Proto.TryGetEntityPrototype(id) is not { } bp) return triangles;
        var root = Get<TransformComponent>(bp) ?? new TransformComponent();
        var scale = root.Scale == default ? Vector3.One : root.Scale;
        var rotation = root.Rotation == default ? Quaternion.Identity : root.Rotation;
        Add(triangles, bp, Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation));

        if (Get<MachineComponent>(bp) is not { } machine) return triangles;
        var at = new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One };
        foreach (var part in machine.Controls ?? new())
        {
            if (Proto.TryGetEntityPrototype(part) is not { } child || Get<MachineControlComponent>(child) is not { } control) continue;
            control.Value = control.Rest;
            var (position, turn) = MachineControlGeometry.Pose(in at, in control);
            AddAt(triangles, child, position.ToFloat(), turn);
        }
        foreach (var part in machine.Indicators ?? new())
        {
            if (Proto.TryGetEntityPrototype(part) is not { } child || Get<MachineIndicatorComponent>(child) is not { } indicator) continue;
            AddAt(triangles, child, indicator.Pivot + indicator.Offset, MapMath.Euler(indicator.MountDegrees));
        }
        return triangles;
    }

    private void AddAt(List<IconTriangle> into, EntityPrototype bp, Vector3 position, Quaternion rotation)
    {
        var scale = Get<TransformComponent>(bp)?.Scale ?? Vector3.One;
        Add(into, bp, Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position));
    }

    private void Add(List<IconTriangle> into, EntityPrototype bp, Matrix4x4 place)
    {
        var mesh = Get<LoadMeshComponent>(bp);
        string? path = mesh?.MeshPath;
        List<MaterialSlot>? materials = null;
        if (mesh is { } own) place = Matrix4x4.CreateTranslation(own.Offset) * place;
        // A weapon item carries no mesh of its own: its combat weapon has the model. A plain item is a box.
        if (string.IsNullOrEmpty(path) && Get<WeaponItemComponent>(bp) is { } weapon)
        {
            var def = Proto.TryIndex<Shared.Prototypes.Combat.WeaponDefinitionPrototype>(weapon.Weapon);
            path = def?.Skeleton is { Length: > 0 } skeletal ? skeletal : def?.Model;
            if (def?.Materials.Count > 0) materials = def.Materials;
        }
        if (string.IsNullOrEmpty(path) && Get<ItemComponent>(bp) != null) path = Cube;
        if (string.IsNullOrEmpty(path)) return;
        var slots = Get<MaterialComponent>(bp)?.Slots ?? materials;
        foreach (string file in FilesOf(path)) Add(into, file, slots, place);
    }

    /// <summary>The model files of a mesh path: one, or those of the parts that fit each other as they are.</summary>
    private IEnumerable<string> FilesOf(string path)
    {
        if (CreatureMesh.IdIn(path) is not { } id) return [path];
        if (Proto.TryIndex<CreaturePrototype>(id) is not { } creature) return [];
        return creature.Parts.Where(p => p.Fits).Select(p => p.Part).Prepend(creature.Body)
            .Select(p => Proto.TryIndex<CreaturePartPrototype>(p.Id ?? string.Empty)?.Mesh ?? string.Empty).Where(m => m.Length > 0);
    }

    private void Add(List<IconTriangle> into, string path, List<MaterialSlot>? slots, Matrix4x4 place)
    {
        if (Load(path) is not { } model) return;
        for (int i = 0; i + 2 < model.Indices.Length; i += 3)
        {
            int a = model.Indices[i], b = model.Indices[i + 1], c = model.Indices[i + 2];
            var colour = slots is { Count: > 0 } ? slots[Math.Clamp((int)(model.Slots[a] * slots.Count), 0, slots.Count - 1)].ColorA : Plain;
            into.Add(new IconTriangle(Vector3.Transform(model.Positions[a], place), Vector3.Transform(model.Positions[b], place),
                Vector3.Transform(model.Positions[c], place), colour));
        }
    }

    private T? Get<T>(EntityPrototype bp) where T : struct
    {
        string name = typeof(T).Name[..^"Component".Length];
        return bp.Components.TryGetValue(name, out var fields) && Proto.TryCreateComponent(name, fields, bp.ID, out var built)
            ? (T)built! : null;
    }

    private Model? Load(string path)
    {
        if (_models.TryGetValue(path, out var known)) return known;
        _models[path] = null;
        if (!File.Exists(path)) return null;

        Scene* scene = _assimp.ImportFile(path, (uint)(PostProcessSteps.Triangulate | PostProcessSteps.FlipUVs));
        if (scene == null) return null;
        float unit = SceneScale.MetresPerUnit(scene);
        var positions = new List<Vector3>();
        var indices = new List<int>();
        var slots = new List<float>();
        bool skinned = false;
        for (uint m = 0; m < scene->MNumMeshes; m++) skinned |= scene->MMeshes[m]->MNumBones > 0;
        for (uint m = 0; m < scene->MNumMeshes; m++)
        {
            Mesh* mesh = scene->MMeshes[m];
            int first = positions.Count;
            var node = skinned ? Matrix4x4.Identity : SceneNodes.GlobalOf(scene, m);
            for (uint v = 0; v < mesh->MNumVertices; v++)
            {
                positions.Add(Vector3.Transform(mesh->MVertices[v], node) * unit);
                // The second UV map's U picks the material slot, 0 to 1 over them all (V was flipped on import, U was not).
                slots.Add(mesh->MTextureCoords[1] != null ? mesh->MTextureCoords[1][v].X : 0f);
            }
            for (uint f = 0; f < mesh->MNumFaces; f++)
                if (mesh->MFaces[f].MNumIndices == 3)
                    for (int j = 0; j < 3; j++) indices.Add(first + (int)mesh->MFaces[f].MIndices[j]);
        }
        _assimp.FreeScene(scene);
        return _models[path] = new Model(positions.ToArray(), indices.ToArray(), slots.ToArray());
    }
}
