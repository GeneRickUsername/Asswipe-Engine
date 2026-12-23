using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Writes each machine screen (an indicator of kind Screen) as small lit blocks on its face, from the same replicated
/// level its lamps read. Redone only when the text or the screen's place changes.
/// </summary>
public sealed class MachineScreenSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 12; // after MachineIndicatorSystem has placed the screens

    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent, TransformComponent>();

    private sealed record Shown(string Text, Vector3D<double> At, List<Entity> Pixels);

    private readonly Dictionary<Entity, Shown> _screens = new();
    private readonly List<Entity> _found = new();

    public override void Update(float deltaTime)
    {
        _found.Clear();
        Core.World.Query(in Indicators, (Entity e, ref MachineIndicatorComponent i) =>
        {
            if (i.Kind == IndicatorKind.Screen) _found.Add(e);
        });

        foreach (var gone in _screens.Keys.Where(e => !_found.Contains(e)).ToArray())
        {
            Erase(_screens[gone]);
            _screens.Remove(gone);
        }

        foreach (var screen in _found)
        {
            var indicator = screen.Get<MachineIndicatorComponent>();
            string text = TextOf(in indicator);
            var t = screen.Get<TransformComponent>();
            if (_screens.TryGetValue(screen, out var shown))
            {
                if (shown.Text == text && (shown.At - t.Position).LengthSquared < 1e-8) continue;
                Erase(shown);
            }
            _screens[screen] = new Shown(text, t.Position, Write(text, t));
        }
    }

    private static string TextOf(in MachineIndicatorComponent indicator)
    {
        float level = 0f;
        var machine = indicator.Machine;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<MachineIndicatorStateComponent>())
        {
            var levels = machine.Get<MachineIndicatorStateComponent>().Levels;
            if (levels != null && indicator.Index < levels.Count) level = levels[indicator.Index];
        }
        string text = (level >= indicator.Threshold ? indicator.OnText : indicator.OffText) ?? "";
        return text.Replace("{0}", level.ToString("0.0", CultureInfo.InvariantCulture)).Replace("{0:0}", level.ToString("0", CultureInfo.InvariantCulture));
    }

    private List<Entity> Write(string text, TransformComponent screen)
    {
        var pixels = new List<Entity>();
        int columns = PixelFont.Columns(text);
        if (columns == 0) return pixels;
        // The screen is a box: its scale is its width, height and depth, and its face is +Z.
        float size = MathF.Min(screen.Scale.X / (columns + 2), screen.Scale.Y / (PixelFont.Height + 2));
        foreach (var (x, y) in PixelFont.Lit(text))
        {
            var pixel = Proto.SpawnFromPrototype("MachineScreenPixel");
            if (pixel == Entity.Null) break;
            var local = new Vector3((x - (columns - 1) / 2f) * size, ((PixelFont.Height - 1) / 2f - y) * size, screen.Scale.Z / 2f);
            var t = pixel.Get<TransformComponent>();
            t.Position = screen.Position + Vector3.Transform(local, screen.Rotation).ToDouble();
            t.Rotation = screen.Rotation;
            t.Scale = new Vector3(size * 0.85f, size * 0.85f, size * 0.3f);
            t.WorldMatrix = t.LocalMatrix;
            SetComponent(pixel, t);
            pixels.Add(pixel);
        }
        return pixels;
    }

    private void Erase(Shown shown)
    {
        foreach (var pixel in shown.Pixels)
            if (pixel.IsAlive()) DespawnEntity(pixel);
    }
}
