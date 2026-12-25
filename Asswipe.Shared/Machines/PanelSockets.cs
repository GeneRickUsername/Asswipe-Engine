using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Silk.NET.Maths;

namespace Asswipe.Shared.Machines;

/// <summary>Finding and filling the places a machine's wiring panel can go (<see cref="PanelSocketsComponent"/>).</summary>
public static class PanelSockets
{
    /// <summary>How far (m) off a socket's plane a point can be and still be on it.</summary>
    private const float Off = 0.02f;
    /// <summary>A control this near (m) in front of a socket is in the panel's way.</summary>
    private const float InFront = 0.3f;

    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent>();

    public static IReadOnlyList<PanelSocket> Of(Entity machine) =>
        machine.Has<PanelSocketsComponent>() && machine.Get<PanelSocketsComponent>().Sockets is { } sockets ? sockets : [];

    /// <summary>
    /// A machine's sockets: those written down (Collider Editor, YAML) first, then the model's. Where both have the same name
    /// the one written down counts.
    /// </summary>
    public static List<PanelSocket> Together(IReadOnlyList<PanelSocket> written, IEnumerable<PanelSocket> model)
    {
        var all = new List<PanelSocket>(written);
        all.AddRange(model.Where(m => !written.Any(w => SameName(w.Name, m.Name))));
        return all;
    }

    public static bool SameName(string? a, string? b) => string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>The sockets in an entity's model, in the entity's space.</summary>
    public static IEnumerable<PanelSocket> InModel(LoadMeshComponent model) => string.IsNullOrEmpty(model.MeshPath) ? []
        : ModelPanelSockets.Of(model.MeshPath).Select(s => s with { Center = s.Center + model.Offset });

    /// <summary>Puts a bay at a socket.</summary>
    public static void Place(ref BoardBayComponent bay, in PanelSocket socket) =>
        (bay.Socket, bay.Center, bay.Normal, bay.Up) = (socket.Name, socket.Center, socket.Normal, socket.Up);

    public static BoardFrame FrameOf(in TransformComponent t, in PanelSocket socket)
    {
        var bay = new BoardBayComponent();
        Place(ref bay, in socket);
        return BoardBays.FrameOf(in t, in bay);
    }

    /// <summary>The socket that a point (world) is on, or -1.</summary>
    public static int At(Entity machine, Vector3D<double> point)
    {
        var t = machine.Get<TransformComponent>();
        var sockets = Of(machine);
        int found = -1;
        float nearest = float.MaxValue;
        for (int i = 0; i < sockets.Count; i++)
        {
            var (at, lift) = Local(FrameOf(in t, sockets[i]), point);
            if (!BoardBays.Contains(at) || MathF.Abs(lift) > Off || at.Length() >= nearest) continue;
            (found, nearest) = (i, at.Length());
        }
        return found;
    }

    /// <summary>How far along a line (world) it meets the front of a socket, or null.</summary>
    public static float? Hit(Entity machine, Vector3D<double> origin, Vector3 dir)
    {
        var t = machine.Get<TransformComponent>();
        float? found = null;
        foreach (var socket in Of(machine))
        {
            var frame = FrameOf(in t, in socket);
            float toward = -Vector3.Dot(dir, frame.Normal), distance = Vector3.Dot((origin - frame.Center).ToFloat(), frame.Normal) / toward;
            if (toward < 1e-4f || distance < 0f || distance >= (found ?? float.MaxValue)) continue;
            if (BoardBays.Contains(Local(frame, origin + (dir * distance).ToDouble()).At)) found = distance;
        }
        return found;
    }

    /// <summary>No control or lamp of the machine is where the panel would go.</summary>
    public static bool Free(World world, Entity machine, in PanelSocket socket)
    {
        // In the machine's space, where its controls are.
        var frame = FrameOf(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One }, in socket);
        bool free = true;
        void Look(Vector3 at)
        {
            var (on, lift) = Local(frame, at.ToDouble());
            free &= !(BoardBays.Contains(on) && lift is > -Off and < InFront);
        }
        world.Query(in Controls, (ref MachineControlComponent c) => { if (c.Machine == machine) { Look(c.Pivot); Look(c.Handle); } });
        world.Query(in Indicators, (ref MachineIndicatorComponent i) => { if (i.Machine == machine) Look(i.Pivot); });
        return free;
    }

    private static (Vector2 At, float Lift) Local(in BoardFrame frame, Vector3D<double> point)
    {
        var to = (point - frame.Center).ToFloat();
        return (new Vector2(Vector3.Dot(to, frame.Right), Vector3.Dot(to, frame.Up)), Vector3.Dot(to, frame.Normal));
    }
}
