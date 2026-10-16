namespace Asswipe.Shared.Engine;

public static class InjectionContext
{
    [ThreadStatic]
    public static bool SuppressAutoInject;
}

public abstract class EngineClass
{
    protected EngineClass()
    {
        IoCManager.RegisterInstance(this, GetType());
        foreach (var interfaceType in GetType().GetInterfaces())
        {
            IoCManager.RegisterInstance(this, interfaceType);
        }

        if (!InjectionContext.SuppressAutoInject)
        {
            IoCManager.InjectDependencies(this);
        }
    }

    public void LogInfo(string message) => Console.WriteLine($"[{GetType().Name}] {message}");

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