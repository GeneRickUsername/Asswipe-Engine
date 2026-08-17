public abstract class EngineClass
{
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
