using System.Numerics;

using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components;
using Asswipe.Shared.Extensions;

namespace Asswipe.Shared.Engine;

public static class HierarchyDebugPrinter
{
    private static double _lastPrintTime;

    public static void PrintTree(World world, double intervalSeconds = 0.1)
    {
        double currentTime = world.GetInfo().WorldTimeTotal;
        if (currentTime - _lastPrintTime < intervalSeconds)
            return; // Throttle execution

        _lastPrintTime = currentTime;

        // Reset cursor to top-left corner of console without clearing buffer
        Console.Write("\x1b[1;1H");
        Console.WriteLine("=== FLECS HIERARCHY DEBUGGER ==========================================");

        // Find all root entities (entities that have a Transform but NO Parent relation)
        // Adjust 'Ecs.ChildOf' or your custom hierarchy tag/relation accordingly
        using Query query = world.QueryBuilder()
            .With<TransformComponent>()
            .Build();

        int printedCount = 0;
        query.Each((Entity rootEntity) =>
        {
            PrintEntityRecursive(rootEntity, depth: 0);
            printedCount++;
        });

        // Clear trailing lines in terminal if entity count changes
        Console.WriteLine($"\nTotal Root Entities: {printedCount}                            ");
        Console.WriteLine("=======================================================================");
    }

    private static void PrintEntityRecursive(Entity entity, int depth)
    {
        string indent = new string(' ', depth * 2);
        string name = entity.Name() ?? $"Entity #{entity.Id}";

        // Read Transform
        string posStr = "No Transform";
        if (entity.Has<TransformComponent>())
        {
            ref readonly var transform = ref entity.Get<TransformComponent>();
            Vector3 pos = transform.WorldMatrix.GetTranslation().ToFloat(); ;
            posStr = $"Pos: ({pos.X:F2}, {pos.Y:F2}, {pos.Z:F2})";
        }
        if (entity.Has<RenderMeshComponent>())
        {
            posStr += " [Mesh]";
        }

        // Print formatted line (pad right to overwrite residual terminal characters)
        string line = $"{indent}â””â”€ [{name}] -> {posStr}";
        Console.WriteLine(line.PadRight(80));

        // Traverse children using Flecs built-in 'Ecs.ChildOf' target
        entity.Children((Entity child) =>
        {
            PrintEntityRecursive(child, depth + 1);
        });
    }
}
