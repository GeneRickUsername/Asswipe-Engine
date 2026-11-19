using System.Diagnostics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Mesh;

namespace Asswipe.Shared.Engine;

public static class HierarchyDebugPrinter
{
    private static double _lastPrintTime;
    private static readonly Stopwatch Stopwatch = Stopwatch.StartNew();

    public static void PrintTree(World world, double intervalSeconds = 0.1)
    {
        double currentTime = Stopwatch.Elapsed.TotalSeconds;
        if (currentTime - _lastPrintTime < intervalSeconds)
            return; // Throttle execution

        _lastPrintTime = currentTime;

        // Reset cursor to top-left corner of console without clearing buffer
        Console.Write("\x1b[1;1H");
        Console.WriteLine("=== ARCH HIERARCHY DEBUGGER ===========================================");

        // Define an Arch QueryDescription for entities with a TransformComponent
        var queryDescription = new QueryDescription().WithAll<TransformComponent>();

        int printedCount = 0;

        // Arch query iteration syntax
        world.Query(in queryDescription, (Entity entity, ref TransformComponent transform) =>
        {
            // If you have a ParentComponent, you can filter for roots here:
            // if (world.Has<ParentComponent>(entity)) return; 

            PrintEntityDetails(entity, ref transform, depth: 0);
            printedCount++;
        });

        // Clear trailing lines in terminal if entity count changes
        Console.WriteLine($"\nTotal Entities Printed: {printedCount}                            ");
        Console.WriteLine("=======================================================================");
    }

    private static void PrintEntityDetails(Entity entity, ref TransformComponent transform, int depth)
    {
        string indent = new string(' ', depth * 2);

        // If you store entity names in a custom component, retrieve it here. 
        // Otherwise, fall back to the Arch Entity ID.
        string name = $"Entity #{entity.Id}";
        // if (entity.Has<NameComponent>()) name = entity.Get<NameComponent>().Name;

        string posStr = "No Transform";
        try
        {
            var pos = transform.WorldMatrix.GetTranslation();
            posStr = $"Pos: ({pos.X:F2}, {pos.Y:F2}, {pos.Z:F2})";
        }
        catch
        {
            // Fallback if matrix translation fails
        }

        if (entity.Has<RenderMeshComponent>())
        {
            posStr += " [Mesh]";
        }

        // Print formatted line (pad right to overwrite residual terminal characters)
        string line = $"{indent}└── [{name}] -> {posStr}";
        Console.WriteLine(line.PadRight(80));

        // Note: If you implement a custom Parent/Child component system in Arch, 
        // you would query children components here instead of Flecs' built-in entity.Children()
    }
}