using System.Diagnostics;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Keeps an editor from being closed with unsaved work by one slip: the first try is held back, a second one soon after goes through.</summary>
public sealed class UnsavedGuard
{
    public const string Message = "You have unsaved changes. Save them, or do that again to leave without saving.";

    private const double AskedForSeconds = 5.0;
    // Escape reaches both the editor and the screen system in one frame: that is one try.
    private const double SameTrySeconds = 0.15;

    private readonly Func<double> _now;
    private double _asked = double.NegativeInfinity;

    public UnsavedGuard(Func<double>? now = null)
    {
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed.TotalSeconds);
    }

    /// <summary>True when the user has to be asked first.</summary>
    public bool Holds(bool unsaved)
    {
        if (!unsaved) return false;
        double since = _now() - _asked;
        if (since <= SameTrySeconds) return true;
        if (since <= AskedForSeconds) { _asked = double.NegativeInfinity; return false; }
        _asked = _now();
        return true;
    }
}
