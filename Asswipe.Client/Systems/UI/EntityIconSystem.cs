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
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Craft;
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

    private const int Size = 64, PerRow = 8, PerPage = PerRow * PerRow, PerFrame = 4;
    private const string Cube = "Assets/Models/cube.obj";
    private static readonly Vector3 Plain = new(0.45f, 0.50f, 0.56f);

    private sealed record Model(Vector3[] Positions, int[] Indices, float[] Slots, Vector3 BoundsMin, Vector3 BoundsMax);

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

    /// <summary>Returns the cached local-space bounding box center &amp; size of a mesh file (for accurate editor snap nodes).</summary>
    public bool TryGetMeshBounds(string path, out Vector3 center, out Vector3 size)
    {
        center = Vector3.Zero;
        size = Vector3.One;
        if (string.IsNullOrWhiteSpace(path) || Load(path) is not { } model || model.Positions.Length == 0)
            return false;
        center = (model.BoundsMin + model.BoundsMax) * 0.5f;
        size = Vector3.Max(model.BoundsMax - model.BoundsMin, new Vector3(0.02f));
        return true;
    }

    /// <summary>The model of a prototype in its own axes.</summary>
    public IReadOnlyList<IconTriangle> ModelOf(string id) => Triangles(id);

    /// <summary>The prototype's model as it spawns: its own mesh, a direct <c>mesh:</c> path, a <c>block:</c> or <c>pipe:</c>, or a machine's controls and indicators.</summary>
    private List<IconTriangle> Triangles(string id)
    {
        var triangles = new List<IconTriangle>();
        if (id.StartsWith("mesh:", StringComparison.Ordinal))
        {
            string meshPath = id["mesh:".Length..];
            foreach (string file in FilesOf(meshPath)) Add(triangles, file, null, Matrix4x4.Identity);
            return triangles;
        }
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
        // A weapon item carries no mesh of its own: its combat weapon has the model. A plain item or visual-only vehicle part is a box.
        if (string.IsNullOrEmpty(path) && Get<WeaponItemComponent>(bp) is { } weapon)
        {
            var def = Proto.TryIndex<Shared.Prototypes.Combat.WeaponDefinitionPrototype>(weapon.Weapon);
            path = def?.Skeleton is { Length: > 0 } skeletal ? skeletal : def?.Model;
            if (def?.Materials.Count > 0) materials = def.Materials;
        }
        if (string.IsNullOrEmpty(path))
        {
            static void AppendCraftMesh(List<IconTriangle> dst, CraftMeshData built, Matrix4x4 xform, Vector3? fallbackCol = null)
            {
                for (int i = 0; i + 2 < built.SolidIndices.Count; i += 3)
                {
                    var va = built.SolidVertices[(int)built.SolidIndices[i]];
                    var vb = built.SolidVertices[(int)built.SolidIndices[i + 1]];
                    var vc = built.SolidVertices[(int)built.SolidIndices[i + 2]];
                    var col = fallbackCol ?? new Vector3(va.Color.X, va.Color.Y, va.Color.Z);
                    dst.Add(new IconTriangle(Vector3.Transform(va.Position, xform), Vector3.Transform(vb.Position, xform), Vector3.Transform(vc.Position, xform), col));
                }
                for (int i = 0; i + 2 < built.GlassIndices.Count; i += 3)
                {
                    var va = built.GlassVertices[(int)built.GlassIndices[i]];
                    var vb = built.GlassVertices[(int)built.GlassIndices[i + 1]];
                    var vc = built.GlassVertices[(int)built.GlassIndices[i + 2]];
                    var col = new Vector3(0.45f, 0.72f, 0.85f);
                    dst.Add(new IconTriangle(Vector3.Transform(va.Position, xform), Vector3.Transform(vb.Position, xform), Vector3.Transform(vc.Position, xform), col));
                }
            }

            // Continuous craft parts (hulls, frames, procedural running gear, wings, pipes, hatches): render real isometric mesh thumbnails!
            if (Get<HullCageComponent>(bp) is { } hullComp)
            {
                var cage = CraftDesign.ResolveHull(ref hullComp);
                if (cage != null && cage.Vertices.Count > 0)
                {
                    AppendCraftMesh(into, HullCageMesher.BuildMesh(cage), place, new Vector3(0.36f, 0.42f, 0.34f));
                    return;
                }
            }
            if (Get<FrameGraphComponent>(bp) is { } frameComp)
            {
                var graph = CraftDesign.ResolveFrame(ref frameComp);
                if (graph != null && graph.Beams.Count > 0)
                {
                    AppendCraftMesh(into, graph.BuildMesh(6), place, new Vector3(0.55f, 0.60f, 0.66f));
                    return;
                }
            }
            if (Get<TrackAssemblyComponent>(bp) is { } trk)
            {
                AppendCraftMesh(into, trk.Resolve().BuildMesh(6), place, new Vector3(0.28f, 0.30f, 0.32f));
                return;
            }
            if (Get<WheelAssemblyComponent>(bp) is { } whl)
            {
                AppendCraftMesh(into, whl.Resolve().BuildMesh(6), place, new Vector3(0.24f, 0.26f, 0.28f));
                return;
            }
            if (Get<WingAssemblyComponent>(bp) is { } wng)
            {
                AppendCraftMesh(into, wng.Resolve().BuildMesh(6), place, new Vector3(0.62f, 0.66f, 0.72f));
                return;
            }
            if (Get<ContinuousPipeGraphComponent>(bp) != null)
            {
                AddBoxTriangles(into, new(-0.08f, -0.08f, -0.55f), new(0.08f, 0.08f, 0.55f), new(0.72f, 0.58f, 0.34f));
                return;
            }
            if (Get<Asswipe.Shared.Components.Cars.HatchComponent>(bp) is { } hatch)
            {
                Vector3 half = Vector3.Max(hatch.LidSize, new Vector3(0.65f, 0.08f, 0.65f)) * 0.5f;
                AddBoxTriangles(into, -half, half, new(0.38f, 0.44f, 0.36f));
                AddBoxTriangles(into, new(-0.12f, half.Y, -0.12f), new(0.12f, half.Y + 0.06f, 0.12f), new(0.72f, 0.62f, 0.28f));
                return;
            }
        }
        if (string.IsNullOrEmpty(path) && (Get<ItemComponent>(bp) != null || Get<Asswipe.Shared.Components.Cars.AeroSurfaceComponent>(bp) != null
            || Get<Asswipe.Shared.Components.Cars.AeroPropulsorComponent>(bp) != null || Get<Asswipe.Shared.Components.Cars.HullMetaballComponent>(bp) != null
            || Get<MachineComponent>(bp) != null))
        {
            if (Get<Asswipe.Shared.Components.Cars.AeroSurfaceComponent>(bp) is { } aero && aero.VisualSize.LengthSquared() > 1e-4f)
                place = Matrix4x4.CreateScale(aero.VisualSize) * place;
            path = Cube;
        }
        if (string.IsNullOrEmpty(path)) return;
        var slots = Get<MaterialComponent>(bp)?.Slots ?? materials;
        foreach (string file in FilesOf(path)) Add(into, file, slots, place);
    }

    private static void AddBoxTriangles(List<IconTriangle> into, Vector3 min, Vector3 max, Vector3 color)
    {
        Vector3 p000 = new(min.X, min.Y, min.Z), p100 = new(max.X, min.Y, min.Z);
        Vector3 p010 = new(min.X, max.Y, min.Z), p110 = new(max.X, max.Y, min.Z);
        Vector3 p001 = new(min.X, min.Y, max.Z), p101 = new(max.X, min.Y, max.Z);
        Vector3 p011 = new(min.X, max.Y, max.Z), p111 = new(max.X, max.Y, max.Z);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            into.Add(new IconTriangle(a, b, c, color));
            into.Add(new IconTriangle(a, c, d, color));
        }
        Quad(p001, p101, p111, p011); Quad(p100, p000, p010, p110);
        Quad(p010, p011, p111, p110); Quad(p001, p000, p100, p101);
        Quad(p101, p100, p110, p111); Quad(p000, p001, p011, p010);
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
        Vector3 bMin = new(float.MaxValue), bMax = new(float.MinValue);
        for (uint m = 0; m < scene->MNumMeshes; m++)
        {
            Mesh* mesh = scene->MMeshes[m];
            int first = positions.Count;
            var node = skinned ? Matrix4x4.Identity : SceneNodes.GlobalOf(scene, m);
            for (uint v = 0; v < mesh->MNumVertices; v++)
            {
                Vector3 pos = Vector3.Transform(mesh->MVertices[v], node) * unit;
                positions.Add(pos);
                bMin = Vector3.Min(bMin, pos);
                bMax = Vector3.Max(bMax, pos);
                // The second UV map's U picks the material slot, 0 to 1 over them all (V was flipped on import, U was not).
                slots.Add(mesh->MTextureCoords[1] != null ? mesh->MTextureCoords[1][v].X : 0f);
            }
            for (uint f = 0; f < mesh->MNumFaces; f++)
                if (mesh->MFaces[f].MNumIndices == 3)
                    for (int j = 0; j < 3; j++) indices.Add(first + (int)mesh->MFaces[f].MIndices[j]);
        }
        _assimp.FreeScene(scene);
        if (positions.Count == 0) bMin = bMax = Vector3.Zero;
        return _models[path] = new Model(positions.ToArray(), indices.ToArray(), slots.ToArray(), bMin, bMax);
    }
}
