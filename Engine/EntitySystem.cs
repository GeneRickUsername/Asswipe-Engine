using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Asswipe.Engine;

public abstract class EntitySystem : IEntitySystem
{
    public abstract void RegisterSystem(World world);

    public void LogInfo(string message)
    {
        Console.WriteLine($"[{this.GetType().Name}] {message}");
    }

    public void LogWarning(string message)
    {
        var previousColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"[{this.GetType().Name} Warning] {message}");
        Console.ForegroundColor = previousColor;
    }

    public void LogError(string message)
    {
        var previousColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine($"[{this.GetType().Name} Error] {message}");
        Console.ForegroundColor = previousColor;
    }
}
