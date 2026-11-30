namespace Asswipe.Engine;

public static class InjectionContext
{
    [ThreadStatic]
    public static bool SuppressAutoInject;
}

